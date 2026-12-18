using System.Diagnostics;
using System.Text;

namespace GitHubGreen.Core;

public sealed class AppCore
{
    private readonly object _gate = new();
    private readonly string _exePath;
    private readonly string _dataDir;
    private readonly string _backupsDir;
    private readonly string _hostsPath;
    private readonly bool _portable;
    private ScanResult? _scan;
    private long _hostsAppliedAt;
    private bool _autoStart;
    private bool _scanning;
    private bool _accelerating;
    private UpdateInfo _update = new() { CurrentVersion = AppInfo.Version, State = "idle" };
    private UpdateService _updateService;

    public event Action<string, string, string>? Notified;

    public string DataDir => _dataDir;
    public string BackupsDir => _backupsDir;
    public string HostsPath => _hostsPath;
    public string ExePath => _exePath;
    public bool Portable => _portable;

    public AppCore(string? exePath = null, string? dataDirOverride = null)
    {
        _exePath = exePath ?? Compat.ExecutablePath();
        var exeDir = Path.GetDirectoryName(_exePath) ?? AppDomain.CurrentDomain.BaseDirectory;
        string dataDir;
        var portable = false;
        if (!string.IsNullOrWhiteSpace(dataDirOverride))
        {
            dataDir = Path.GetFullPath(dataDirOverride!);
            Directory.CreateDirectory(dataDir);
        }
        else
        {
            var candidate = Path.Combine(exeDir, "GitHubGreen-data");
            try
            {
                Directory.CreateDirectory(candidate);
                var probe = Path.Combine(candidate, ".write-test");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                dataDir = candidate;
                portable = true;
            }
            catch
            {
                dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GitHubGreen");
                Directory.CreateDirectory(dataDir);
            }
        }
        _dataDir = dataDir;
        _backupsDir = Path.Combine(dataDir, "backups");
        _hostsPath = Environment.GetEnvironmentVariable("GITHUBGREEN_HOSTS_FILE") is { Length: > 0 } hp ? hp : HostsService.DefaultPath();
        _portable = portable;
        Directory.CreateDirectory(_backupsDir);

        LoadState();
        try { StartupService.SetEnabled(_exePath, _autoStart); } catch { }
        _updateService = new UpdateService(
            () => Path.Combine(_dataDir, "updates"),
            mutate => MutateUpdate(mutate));
        SaveState();
    }

    private string StatePath => Path.Combine(_dataDir, "state.json");

    public void Notify(string title, string message, string type = "info") => Notified?.Invoke(title, message, type);

    private void LoadState()
    {
        try
        {
            if (!File.Exists(StatePath)) return;
            var ps = Json.Deserialize<PersistedState>(File.ReadAllText(StatePath)) ?? new PersistedState();
            _scan = ps.Scan;
            _hostsAppliedAt = ps.HostsAppliedAt;
            _autoStart = ps.AutoStart;
        }
        catch
        {
            try { File.Move(StatePath, StatePath + ".corrupt-" + TimeUtil.NowMs()); } catch { }
        }
    }

    private UpdateInfo UpdateSnapshot() { lock (_gate) { var u = _update; return new UpdateInfo { CurrentVersion = u.CurrentVersion, LatestVersion = u.LatestVersion, HasUpdate = u.HasUpdate, ReleaseUrl = u.ReleaseUrl, Notes = u.Notes, AssetName = u.AssetName, AssetUrl = u.AssetUrl, DownloadedPath = u.DownloadedPath, State = u.State, Error = u.Error, CheckedAt = u.CheckedAt }; } }
    private void MutateUpdate(Action<UpdateInfo> fn) { lock (_gate) fn(_update); }

    public void SaveState()
    {
        try
        {
            PersistedState ps;
            lock (_gate) ps = new PersistedState { Scan = _scan, HostsAppliedAt = _hostsAppliedAt, AutoStart = _autoStart };
            var tmp = StatePath + ".tmp";
            File.WriteAllText(tmp, Json.Serialize(ps), new UTF8Encoding(false));
            Compat.MoveReplace(tmp, StatePath);
        }
        catch { /* best effort */ }
    }

    public AppState State
    {
        get
        {
            AppState st;
            lock (_gate)
            {
                st = new AppState
                {
                    Version = AppInfo.Version,
                    AutoStart = _autoStart,
                    Scan = _scan,
                    Busy = new BusyInfo { Scanning = _scanning, Accelerating = _accelerating },
                    Update = UpdateSnapshot(),
                    Platform = new PlatformInfo { OS = "windows", Arch = "amd64", DataDir = _dataDir, Executable = _exePath, Portable = _portable },
                };
            }
            var h = new HostsInfo { Path = _hostsPath, Writable = HostsService.CanWrite(_hostsPath), NeedsElevation = !HostsService.CanWrite(_hostsPath) };
            try
            {
                var content = HostsService.ReadHosts(_hostsPath);
                if (HostsService.HasManagedBlock(content))
                {
                    h.Applied = true;
                    var (entries, updated) = HostsService.ManagedInfo(content);
                    h.Entries = entries;
                    h.AppliedAt = updated != 0 ? updated : _hostsAppliedAt;
                }
            }
            catch { }
            st.Hosts = h;
            return st;
        }
    }

    // ------------------------------ Scan & Hosts-only acceleration ------------------------------

    private async Task<ScanResult> RunScanCoreAsync(CancellationToken ct = default)
    {
        var scan = await Scanner.RunAsync(ct).ConfigureAwait(false);
        lock (_gate) _scan = scan;
        SaveState();
        return scan;
    }

    public async Task ScanAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_scanning) throw new InvalidOperationException("正在测速中，请稍候");
            _scanning = true;
        }
        try
        {
            var scan = await RunScanCoreAsync(ct).ConfigureAwait(false);
            var ok = scan.Domains.Where(d => d.Ok).ToList();
            if (ok.Count > 0)
                Notify("线路优选完成", $"{ok.Count}/{scan.Domains.Count} 个域名可用 · 最快 {ok.Min(d => d.LatencyMs)} ms", "success");
            else
                Notify("未找到可用线路", "所有候选 IP 均未通过验证，请检查网络后重试。", "warn");
        }
        finally { lock (_gate) _scanning = false; }
    }

    public async Task AccelerateAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_accelerating) throw new InvalidOperationException("正在加速中，请稍候");
            _accelerating = true;
            _scanning = true;
        }
        try
        {
            var scan = await RunScanCoreAsync(ct).ConfigureAwait(false);
            if (!scan.Domains.Any(d => d.Ok && !string.IsNullOrEmpty(d.Ip)))
                throw new InvalidOperationException("未找到可用线路，请检查网络后重试。");
            var entries = await ApplyHostsBlockAsync(scan).ConfigureAwait(false);
            Notify("Hosts 加速已开启", $"{entries} 条优选 IP 已写入 Hosts 并生效；修改前已自动备份。", "success");
        }
        finally
        {
            lock (_gate) { _scanning = false; _accelerating = false; }
        }
    }

    // ------------------------------ Hosts ------------------------------

    private async Task<int> ApplyHostsBlockAsync(ScanResult scan)
    {
        var now = TimeUtil.NowMs();
        var block = HostsService.BuildBlock(scan.Domains, now);
        var entries = HostsService.ValidateBlock(block);
        if (entries == 0) throw new InvalidOperationException("没有可写入的优选 IP");
        var current = HostsService.ReadHosts(_hostsPath);
        var desired = HostsService.UpsertManagedBlock(current, block);
        await ReplaceHostsContentAsync(desired).ConfigureAwait(false);
        lock (_gate) _hostsAppliedAt = now;
        SaveState();
        return entries;
    }

    public bool AutoStart
    {
        get { lock (_gate) return _autoStart; }
    }

    public void SetAutoStart(bool enabled)
    {
        StartupService.SetEnabled(_exePath, enabled);
        lock (_gate) _autoStart = enabled;
        SaveState();
        Notify(enabled ? "已开启开机启动" : "已关闭开机启动",
            enabled ? "登录 Windows 后会自动启动 GitHubGreen。" : "已从当前用户启动项中移除 GitHubGreen。",
            "success");
    }

    public const int AutoRefreshIntervalMinutes = 30;

    /// <summary>Re-scan routes and update the managed Hosts block while acceleration is active.</summary>
    public async Task<bool> AutoRefreshHostsAsync(CancellationToken ct = default)
    {
        if (!HostsService.HasManagedBlock(HostsService.ReadHosts(_hostsPath))) return false;
        lock (_gate)
        {
            if (_scanning || _accelerating) return false;
            _scanning = true;
            _accelerating = true;
        }
        try
        {
            var scan = await RunScanCoreAsync(ct).ConfigureAwait(false);
            if (!scan.Domains.Any(d => d.Ok && !string.IsNullOrEmpty(d.Ip)))
            {
                Notify("自动更新 Hosts 失败", "没有可用线路，已保留现有 Hosts 标记区块。", "warn");
                return false;
            }
            var entries = await ApplyHostsBlockAsync(scan).ConfigureAwait(false);
            Notify("Hosts 已自动更新", $"{entries} 条优选 IP 已刷新并写入 Hosts。", "success");
            return true;
        }
        finally
        {
            lock (_gate) { _scanning = false; _accelerating = false; }
        }
    }

    public async Task HostsApplyAsync(CancellationToken ct = default)
    {
        ScanResult? scan;
        lock (_gate) scan = _scan;
        if (scan == null || !scan.Domains.Any(d => d.Ok && !string.IsNullOrEmpty(d.Ip)))
        {
            scan = await RunScanCoreAsync(ct).ConfigureAwait(false);
            if (!scan.Domains.Any(d => d.Ok && !string.IsNullOrEmpty(d.Ip))) throw new InvalidOperationException("没有可用的优选 IP，未修改 Hosts；请检查网络后重试");
        }
        var entries = await ApplyHostsBlockAsync(scan).ConfigureAwait(false);
        Notify("Hosts 已写入", $"{entries} 条优选记录已生效；修改前已自动备份。", "success");
    }

    public async Task HostsRemoveAsync()
    {
        var current = HostsService.ReadHosts(_hostsPath);
        if (!HostsService.HasManagedBlock(current)) { lock (_gate) _hostsAppliedAt = 0; SaveState(); return; }
        await ReplaceHostsContentAsync(HostsService.RemoveManagedBlock(current)).ConfigureAwait(false);
        lock (_gate) _hostsAppliedAt = 0;
        SaveState();
        Notify("已停止 Hosts 加速", "仅移除了 GitHubGreen 标记区块，其他 Hosts 记录保持不变。", "success");
    }

    private Task ReplaceHostsContentAsync(string desired)
    {
        ReplaceHostsContentCore(desired);
        return Task.CompletedTask;
    }

    private void ReplaceHostsContentCore(string desired)
    {
        HostsService.ValidateContent(desired);
        if (HostsService.CanWrite(_hostsPath))
        {
            HostsService.WriteWithBackup(_backupsDir, _hostsPath, desired);
            if (HostsService.ReadHosts(_hostsPath) != desired) throw new InvalidOperationException("写入后校验失败，hosts 内容与预期不一致");
            return;
        }
        // Elevate through UAC by re-launching this executable with the helper arguments.
        var pending = Path.Combine(_dataDir, "hosts-pending.txt");
        var status = Path.Combine(_dataDir, "hosts-elevate-status.json");
        File.WriteAllText(pending, desired, new UTF8Encoding(false));
        try { if (File.Exists(status)) File.Delete(status); } catch { }
        try
        {
            var psi = new ProcessStartInfo(_exePath)
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                Arguments = $"--apply-hosts \"{pending}\" \"{_hostsPath}\" \"{_backupsDir}\" \"{status}\"",
            };
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("无法启动管理员授权程序");
            p.WaitForExit(120000);
            if (!p.HasExited) throw new TimeoutException("等待管理员授权超时");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException(ex.NativeErrorCode == 1223 ? "管理员授权被取消，Hosts 未修改" : "无法请求管理员授权: " + ex.Message, ex);
        }
        if (File.Exists(status))
        {
            try
            {
                var doc = Json.Parse(File.ReadAllText(status));
                var ok = doc.TryGetProperty("ok", out var okEl) && okEl.AsBool();
                if (ok) return;
                var err = doc.TryGetProperty("error", out var e) ? e.AsString() ?? "" : "";
                throw new InvalidOperationException("Hosts 写入失败: " + err);
            }
            catch (JsonParseException) { }
        }
        if (HostsService.ReadHosts(_hostsPath) == desired) return;
        throw new InvalidOperationException("管理员操作未完成，Hosts 未修改");
    }

    public async Task<bool> CheckUpdateAsync(CancellationToken ct = default)
    {
        try { await _updateService.CheckAsync(ct).ConfigureAwait(false); return true; }
        catch (InvalidOperationException) { return false; }
    }

    public async Task<string> DownloadUpdateAsync(Action<long, long>? progress = null, CancellationToken ct = default)
    {
        var info = UpdateSnapshot();
        return await _updateService.DownloadAsync(info, progress, ct).ConfigureAwait(false);
    }

    public void CleanupOnShutdown()
    {
        try { SaveState(); } catch { }
    }
}
