using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace GitHubGreen.Core;

public sealed class AppCore : IDisposable
{
    private readonly object _gate = new();
    private readonly string _exePath;
    private readonly string _dataDir;
    private readonly string _downloadsDir;
    private readonly string _backupsDir;
    private readonly string _hostsPath;
    private readonly bool _portable;
    private Settings _settings = new();
    private ScanResult? _scan;
    private List<Mirror> _mirrors = new();
    private long _hostsAppliedAt;
    private GitInfo _git = new();
    private bool _scanning;
    private bool _accelerating;
    private ProxyServer _proxy = new();
    private DownloadManager _downloads;
    private UpdateInfo _update = new() { CurrentVersion = AppInfo.Version, State = "idle" };
    private UpdateService _updateService;

    public event Action<string, string, string>? Notified;

    public string DataDir => _dataDir;
    public string DownloadsDir => _downloadsDir;
    public string BackupsDir => _backupsDir;
    public string HostsPath => _hostsPath;
    public string ExePath => _exePath;
    public bool Portable => _portable;
    public ProxyServer Proxy => _proxy;

    public AppCore(string? exePath = null, string? dataDirOverride = null)
    {
        _exePath = exePath ?? Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "GitHubGreen.exe");
        UpdateService.CleanupOldExecutables(_exePath);
        var exeDir = Path.GetDirectoryName(_exePath) ?? AppContext.BaseDirectory;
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
        _downloadsDir = Path.Combine(dataDir, "downloads");
        _backupsDir = Path.Combine(dataDir, "backups");
        _hostsPath = Environment.GetEnvironmentVariable("GITHUBGREEN_HOSTS_FILE") is { Length: > 0 } hp ? hp : HostsService.DefaultPath();
        _portable = portable;
        Directory.CreateDirectory(_downloadsDir);
        Directory.CreateDirectory(_backupsDir);

        LoadState();
        _proxy = new ProxyServer();
        _proxy.UpdateIps(BuildIpMap(_scan));
        _downloads = new DownloadManager(_downloadsDir, MirrorsSnapshot, OnDownloadsChanged);
        if (File.Exists(StatePath))
        {
            try
            {
                var ps = JsonSerializer.Deserialize<PersistedState>(File.ReadAllText(StatePath), Json.Options);
                if (ps?.Downloads != null) _downloads.Load(ps.Downloads);
            }
            catch { }
        }
        _git = GitService.Detect(_dataDir, ProxyUrl);
        _updateService = new UpdateService(() => _exePath, () => _dataDir, () => _proxy.Running ? $"http://{_proxy.Addr}" : null,
            mutate => MutateUpdate(mutate), () => UpdateSnapshot());
        SaveState();
    }

    private string StatePath => Path.Combine(_dataDir, "state.json");
    public string ProxyUrl => $"http://127.0.0.1:{SettingsSnapshot().ProxyPort}";
    private string? UpdateProxy => _proxy.Running ? $"http://{_proxy.Addr}" : null;

    public void Notify(string title, string message, string type = "info") => Notified?.Invoke(title, message, type);

    private void LoadState()
    {
        try
        {
            if (!File.Exists(StatePath))
            {
                _settings = new Settings();
                _mirrors = MirrorLogic.BuildMirrors(Array.Empty<string>(), Array.Empty<Mirror>());
                return;
            }
            var ps = JsonSerializer.Deserialize<PersistedState>(File.ReadAllText(StatePath), Json.Options) ?? new PersistedState();
            try { _settings = NormalizeSettings(ps.Settings); } catch { _settings = new Settings(); }
            _scan = ps.Scan;
            _hostsAppliedAt = ps.HostsAppliedAt;
            _mirrors = MirrorLogic.BuildMirrors(_settings.CustomMirrors, ps.Mirrors ?? new List<Mirror>());
        }
        catch
        {
            try { File.Move(StatePath, StatePath + ".corrupt-" + TimeUtil.NowMs()); } catch { }
            _settings = new Settings();
            _mirrors = MirrorLogic.BuildMirrors(Array.Empty<string>(), Array.Empty<Mirror>());
        }
    }

    private static Settings NormalizeSettings(Settings input)
    {
        var port = input.ProxyPort == 0 ? 17890 : input.ProxyPort;
        if (port < 1024 || port > 65535) throw new ArgumentException("代理端口必须在 1024–65535 之间");
        var outS = new Settings { ProxyPort = port, AutoAccelerate = input.AutoAccelerate, CustomMirrors = new List<string>() };
        var seen = new HashSet<string>();
        foreach (var raw in input.CustomMirrors ?? new List<string>())
        {
            var line = (raw ?? "").Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var tpl = MirrorLogic.NormalizeTemplate(line);
            if (!seen.Add(tpl)) continue;
            outS.CustomMirrors.Add(tpl);
            if (outS.CustomMirrors.Count > 8) throw new ArgumentException("自定义镜像最多 8 个");
        }
        return outS;
    }

    private Settings SettingsSnapshot() { lock (_gate) return new Settings { ProxyPort = _settings.ProxyPort, AutoAccelerate = _settings.AutoAccelerate, CustomMirrors = _settings.CustomMirrors.ToList() }; }

    private List<Mirror> MirrorsSnapshot() { lock (_gate) return _mirrors.Select(CloneMirror).ToList(); }
    private static Mirror CloneMirror(Mirror m) => new() { Id = m.Id, Name = m.Name, Template = m.Template, Builtin = m.Builtin, Ok = m.Ok, LatencyMs = m.LatencyMs, TestedAt = m.TestedAt, Error = m.Error };

    private UpdateInfo UpdateSnapshot() { lock (_gate) { var u = _update; return new UpdateInfo { CurrentVersion = u.CurrentVersion, LatestVersion = u.LatestVersion, HasUpdate = u.HasUpdate, ReleaseUrl = u.ReleaseUrl, Notes = u.Notes, AssetName = u.AssetName, AssetUrl = u.AssetUrl, ChecksumsUrl = u.ChecksumsUrl, State = u.State, Error = u.Error, Detail = u.Detail, CheckedAt = u.CheckedAt, CanRestart = u.CanRestart }; } }
    private void MutateUpdate(Action<UpdateInfo> fn) { lock (_gate) fn(_update); }

    public void SaveState()
    {
        try
        {
            PersistedState ps;
            lock (_gate)
            {
                ps = new PersistedState { Settings = _settings, Scan = _scan, Mirrors = _mirrors, HostsAppliedAt = _hostsAppliedAt };
            }
            ps.Downloads = _downloads?.Snapshot() ?? new List<DownloadTask>();
            var tmp = StatePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(ps, Json.Options), new UTF8Encoding(false));
            File.Move(tmp, StatePath, true);
        }
        catch { /* best effort */ }
    }

    private void OnDownloadsChanged() => SaveState();

    public Dictionary<string, List<string>> BuildIpMap(ScanResult? scan)
    {
        var map = new Dictionary<string, List<string>>();
        if (scan == null) return map;
        foreach (var d in scan.Domains)
        {
            if (!d.Ok || string.IsNullOrEmpty(d.Ip)) continue;
            var list = new List<string> { d.Ip };
            foreach (var fb in d.FallbackIps ?? new List<string>()) if (!string.IsNullOrEmpty(fb) && !list.Contains(fb)) list.Add(fb);
            map[d.Domain.ToLowerInvariant()] = list;
        }
        if (map.TryGetValue("github.com", out var gh) && !map.ContainsKey("www.github.com")) map["www.github.com"] = gh.ToList();
        return map;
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
                    Settings = new Settings { ProxyPort = _settings.ProxyPort, AutoAccelerate = _settings.AutoAccelerate, CustomMirrors = _settings.CustomMirrors.ToList() },
                    Scan = _scan, Mirrors = _mirrors.Select(CloneMirror).ToList(), Git = _git, Busy = new BusyInfo { Scanning = _scanning, Accelerating = _accelerating },
                    Update = UpdateSnapshot(),
                    Platform = new PlatformInfo { OS = "windows", Arch = "amd64", DataDir = _dataDir, DownloadsDir = _downloadsDir, Executable = _exePath, Portable = _portable },
                };
            }
            st.Proxy = _proxy.Snapshot();
            st.Downloads = _downloads.Snapshot();
            var h = new HostsInfo { Path = _hostsPath, Writable = HostsService.CanWrite(_hostsPath), NeedsElevation = !HostsService.CanWrite(_hostsPath), Backups = HostsService.ListBackups(_backupsDir) };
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

    // ------------------------------ Scan & accelerate ------------------------------

    private async Task<ScanResult> RunScanCoreAsync(CancellationToken ct = default)
    {
        var scanTask = Scanner.RunAsync(ct);
        var baseFresh = MirrorLogic.BuildMirrors(SettingsSnapshot().CustomMirrors, Array.Empty<Mirror>());
        var mirrorTask = MirrorLogic.CheckMirrorsAsync(baseFresh, NetUtil.CreateFor(_proxy.Running ? $"http://{_proxy.Addr}" : null, TimeSpan.FromSeconds(12)), ct);
        await Task.WhenAll(scanTask, mirrorTask).ConfigureAwait(false);
        var scan = scanTask.Result;
        var checkedMirrors = mirrorTask.Result;
        lock (_gate)
        {
            _scan = scan;
            var current = MirrorLogic.BuildMirrors(_settings.CustomMirrors, _mirrors);
            var cache = checkedMirrors.ToDictionary(m => $"{m.Id}|{m.Template}", m => m);
            _mirrors = MirrorLogic.Sort(current.Select(m => cache.TryGetValue($"{m.Id}|{m.Template}", out var c)
                ? new Mirror { Id = m.Id, Name = m.Name, Template = m.Template, Builtin = m.Builtin, Ok = c.Ok, LatencyMs = c.LatencyMs, TestedAt = c.TestedAt, Error = c.Error }
                : m));
        }
        _proxy.UpdateIps(BuildIpMap(scan));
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
            var mOk = MirrorsSnapshot().Count(m => m.Ok);
            if (ok.Count > 0)
                Notify("线路优选完成", $"{ok.Count}/{scan.Domains.Count} 个域名可用 · 最快 {ok.Min(d => d.LatencyMs)} ms · {mOk}/{MirrorsSnapshot().Count} 个镜像可用", "success");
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
        }
        try
        {
            ScanResult scan;
            lock (_gate) { _scanning = true; }
            try { scan = await RunScanCoreAsync(ct).ConfigureAwait(false); }
            finally { lock (_gate) _scanning = false; }
            if (!scan.Domains.Any(d => d.Ok)) throw new InvalidOperationException("未找到可用线路，请检查网络后重试。");
            var settings = SettingsSnapshot();
            _proxy.Start(settings.ProxyPort, BuildIpMap(scan));
            string gitMsg = "；未检测到 Git，已跳过 Git 配置";
            if (GitService.IsInstalled())
            {
                var gs = GitService.Apply(_dataDir, $"http://127.0.0.1:{settings.ProxyPort}");
                lock (_gate) _git = gs;
                gitMsg = "；Git 已配置";
            }
            var ok = scan.Domains.Count(d => d.Ok);
            Notify("加速已开启", $"已优选 {ok}/{scan.Domains.Count} 个域名；本地代理 127.0.0.1:{settings.ProxyPort} 已启动{gitMsg}", "success");
            SaveState();
        }
        finally { lock (_gate) _accelerating = false; }
    }

    public void StopAccelerate()
    {
        _proxy.Stop();
        var url = ProxyUrl;
        if (GitService.IsInstalled())
        {
            var gs = GitService.Detect(_dataDir, url);
            if (gs.Managed)
            {
                gs = GitService.Revert(_dataDir, url);
                lock (_gate) _git = gs;
            }
        }
        Notify("已停止加速", "本地代理已停止，Git 配置已还原；Hosts 区块（如有）保持不变。", "success");
        SaveState();
    }

    public void ProxyStart()
    {
        var s = SettingsSnapshot();
        ScanResult? scan;
        lock (_gate) scan = _scan;
        _proxy.Start(s.ProxyPort, BuildIpMap(scan));
        Notify("代理已启动", $"HTTP 代理监听 127.0.0.1:{s.ProxyPort}，PAC 自动分流地址已就绪。", "success");
    }

    public void ProxyStop()
    {
        _proxy.Stop();
        Notify("代理已停止", "本地端口已关闭，系统其他网络不受影响。", "success");
    }

    public void GitApply()
    {
        var s = SettingsSnapshot();
        if (!_proxy.Running)
        {
            ScanResult? scan; lock (_gate) scan = _scan;
            _proxy.Start(s.ProxyPort, BuildIpMap(scan));
        }
        var gs = GitService.Apply(_dataDir, $"http://127.0.0.1:{s.ProxyPort}");
        lock (_gate) _git = gs;
        Notify("Git 自动加速已开启", $"Git 的 GitHub 流量将走 127.0.0.1:{s.ProxyPort}。", "success");
        SaveState();
    }

    public void GitRevert()
    {
        var gs = GitService.Revert(_dataDir, ProxyUrl);
        lock (_gate) _git = gs;
        Notify("Git 配置已还原", "已恢复配置前的值，Git 不再经过本地代理。", "success");
        SaveState();
    }

    // ------------------------------ Hosts ------------------------------

    public async Task HostsApplyAsync(CancellationToken ct = default)
    {
        ScanResult? scan;
        lock (_gate) scan = _scan;
        if (scan == null || !scan.Domains.Any(d => d.Ok && !string.IsNullOrEmpty(d.Ip)))
        {
            scan = await RunScanCoreAsync(ct).ConfigureAwait(false);
            if (!scan.Domains.Any(d => d.Ok && !string.IsNullOrEmpty(d.Ip))) throw new InvalidOperationException("没有可用的优选 IP，未修改 Hosts；请检查网络后重试");
        }
        var now = TimeUtil.NowMs();
        var block = HostsService.BuildBlock(scan.Domains, now);
        var entries = HostsService.ValidateBlock(block);
        if (entries == 0) throw new InvalidOperationException("没有可写入的优选 IP");
        var current = HostsService.ReadHosts(_hostsPath);
        var desired = HostsService.UpsertManagedBlock(current, block);
        await ReplaceHostsContentAsync(desired).ConfigureAwait(false);
        lock (_gate) _hostsAppliedAt = now;
        SaveState();
        Notify("Hosts 已写入", $"{entries} 条优选记录已生效；修改前已自动备份，可随时恢复。", "success");
    }

    public async Task HostsRemoveAsync()
    {
        var current = HostsService.ReadHosts(_hostsPath);
        if (!HostsService.HasManagedBlock(current)) { lock (_gate) _hostsAppliedAt = 0; SaveState(); return; }
        await ReplaceHostsContentAsync(HostsService.RemoveManagedBlock(current)).ConfigureAwait(false);
        lock (_gate) _hostsAppliedAt = 0;
        SaveState();
        Notify("已移除 Hosts 加速", "仅移除了 GitHubGreen 标记区块，其他 Hosts 记录保持不变。", "success");
    }

    public async Task HostsRestoreAsync(string backupName)
    {
        if (string.IsNullOrWhiteSpace(backupName) || Path.GetFileName(backupName) != backupName || !backupName.EndsWith(".bak"))
            throw new ArgumentException("备份文件名无效");
        var path = Path.Combine(_backupsDir, backupName);
        if (!File.Exists(path)) throw new FileNotFoundException("备份不存在");
        var content = File.ReadAllText(path);
        await ReplaceHostsContentAsync(content).ConfigureAwait(false);
        long appliedAt = 0;
        try { appliedAt = HostsService.ManagedInfo(HostsService.ReadHosts(_hostsPath)).updatedAt; } catch { }
        lock (_gate) _hostsAppliedAt = appliedAt;
        SaveState();
        Notify("Hosts 已恢复", $"已恢复备份 {HostsService.FormatBackupName(backupName)}；恢复前的文件也已自动备份。", "success");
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
                using var doc = JsonDocument.Parse(File.ReadAllText(status));
                var ok = doc.RootElement.TryGetProperty("ok", out var okEl) && okEl.GetBoolean();
                if (ok) return;
                var err = doc.RootElement.TryGetProperty("error", out var e) ? e.GetString() : "";
                throw new InvalidOperationException("Hosts 写入失败: " + err);
            }
            catch (JsonException) { }
        }
        if (HostsService.ReadHosts(_hostsPath) == desired) return;
        throw new InvalidOperationException("管理员操作未完成，Hosts 未修改");
    }

    // ------------------------------ Mirrors & downloads & settings ------------------------------

    public ConvertResult Convert(string rawUrl) => MirrorLogic.ConvertUrl(rawUrl, MirrorsSnapshot());

    public DownloadTask StartDownload(string url, string mirror) => _downloads.Start(url, mirror);
    public void CancelDownload(string id) => _downloads.Cancel(id);
    public DownloadTask RetryDownload(string id) => _downloads.Retry(id);
    public void RemoveDownload(string id) => _downloads.Remove(id);
    public List<DownloadTask> DownloadTasks() => _downloads.Snapshot();

    public async Task<string> SaveCustomMirrorsAsync(string text, CancellationToken ct = default)
    {
        List<string> parsed;
        try
        {
            parsed = new List<string>();
            var seen = new HashSet<string>();
            foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                var tpl = MirrorLogic.NormalizeTemplate(line);
                if (seen.Add(tpl)) parsed.Add(tpl);
                if (parsed.Count > 8) return "自定义镜像最多 8 个，请精简后再保存。";
            }
            lock (_gate) { _settings.CustomMirrors = parsed; _mirrors = MirrorLogic.BuildMirrors(parsed, _mirrors); }
            SaveState();
        }
        catch (Exception ex) { return ex.Message; }
        try { await ScanAsync(ct).ConfigureAwait(false); } catch (InvalidOperationException) { }
        return "";
    }

    public Task<(Settings settings, string warning)> UpdateSettingsAsync(int port, bool autoAccelerate, List<string> customMirrors, CancellationToken ct = default)
    {
        var result = UpdateSettingsCore(port, autoAccelerate, customMirrors);
        _ = ct;
        return Task.FromResult(result);
    }

    private (Settings settings, string warning) UpdateSettingsCore(int port, bool autoAccelerate, List<string> customMirrors)
    {
        if (port == 0) lock (_gate) port = _settings.ProxyPort;
        Settings newS;
        try { newS = NormalizeSettings(new Settings { ProxyPort = port, AutoAccelerate = autoAccelerate, CustomMirrors = customMirrors }); }
        catch (Exception ex) { throw new InvalidOperationException(ex.Message, ex); }
        Settings old;
        bool wasRunning, wasManaged;
        lock (_gate)
        {
            old = _settings; wasRunning = _proxy.Running; wasManaged = _git.Managed;
        }
        var portChanged = newS.ProxyPort != old.ProxyPort;
        if (portChanged && wasRunning)
        {
            try { _proxy.Start(newS.ProxyPort, BuildIpMap(State.Scan)); }
            catch
            {
                try { _proxy.Start(old.ProxyPort, BuildIpMap(State.Scan)); } catch { }
                throw;
            }
        }
        lock (_gate)
        {
            _settings = newS;
            _mirrors = MirrorLogic.BuildMirrors(newS.CustomMirrors, _mirrors);
        }
        var warning = "";
        if (portChanged && wasManaged)
        {
            try { _git = GitService.Apply(_dataDir, $"http://127.0.0.1:{newS.ProxyPort}"); }
            catch (Exception ex) { warning = "设置已保存，但同步 Git 代理配置失败: " + ex.Message; }
        }
        lock (_gate) _git = GitService.Detect(_dataDir, $"http://127.0.0.1:{newS.ProxyPort}");
        SaveState();
        return (newS, warning);
    }

    public async Task<bool> CheckUpdateAsync(CancellationToken ct = default)
    {
        try { await _updateService.CheckAsync(ct).ConfigureAwait(false); return true; }
        catch (InvalidOperationException) { return false; }
    }

    public async Task ApplyUpdateAsync(CancellationToken ct = default)
    {
        await _updateService.ApplyAsync(ct).ConfigureAwait(false);
    }

    public bool ScheduleRestart()
    {
        return _updateService.RelaunchAfterDelay();
    }

    public void CleanupOnShutdown()
    {
        try
        {
            _proxy.Stop();
            var url = ProxyUrl;
            if (GitService.IsInstalled())
            {
                var gs = GitService.Detect(_dataDir, url);
                if (gs.Managed)
                {
                    gs = GitService.Revert(_dataDir, url);
                    lock (_gate) _git = gs;
                }
            }
            SaveState();
        }
        catch { }
    }

    public void Dispose()
    {
        _proxy.Dispose();
    }
}
