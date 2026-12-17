using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GitHubGreen.Core;

public sealed class UpdateService
{
    private readonly Func<string> _getExe;
    private readonly Func<string> _getDataDir;
    private readonly Func<string?> _getProxyUrl;
    private readonly Action<Action<UpdateInfo>> _mutate;
    private readonly Func<UpdateInfo> _read;

    public UpdateService(Func<string> getExe, Func<string> getDataDir, Func<string?> getProxyUrl, Action<Action<UpdateInfo>> mutate, Func<UpdateInfo> read)
    {
        _getExe = getExe; _getDataDir = getDataDir; _getProxyUrl = getProxyUrl; _mutate = mutate; _read = read;
    }

    public static bool IsNewer(string latest, string current) => NetUtil.VersionToNumber(latest) > NetUtil.VersionToNumber(current);

    public static string? FindChecksum(string sumsText, string assetName)
    {
        foreach (var line in sumsText.Replace("\r\n", "\n").Split('\n'))
        {
            var f = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (f.Length == 2 && f[1].TrimStart('*') == assetName) return f[0].ToLowerInvariant();
        }
        return null;
    }

    public static string? PickWindowsAsset(JsonElement assets, out string checksumsUrl)
    {
        checksumsUrl = "";
        string? asset = null;
        foreach (var a in assets.EnumerateArray())
        {
            var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            var url = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
            if (name == "SHA256SUMS.txt") checksumsUrl = url;
            else if (name.StartsWith("GitHubGreen-") && name.EndsWith("-windows-amd64.zip")) asset = url;
        }
        return asset;
    }

    public async Task CheckAsync(CancellationToken ct = default)
    {
        var current = AppInfo.Version;
        _mutate(u => { u.CurrentVersion = current; u.State = "checking"; u.Error = ""; u.Detail = ""; });
        try
        {
            using var client = NetUtil.CreateFor(_getProxyUrl(), Timeout.InfiniteTimeSpan);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(20000);
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{AppInfo.Repo}/releases/latest");
            req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            req.Headers.TryAddWithoutValidation("User-Agent", $"GitHubGreen/{current}");
            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            if (resp.StatusCode != System.Net.HttpStatusCode.OK) throw new HttpRequestException($"GitHub API HTTP {(int)resp.StatusCode}");
            await using var stream = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token).ConfigureAwait(false);
            var root = doc.RootElement;
            var tag = root.TryGetProperty("tag_name", out var t) ? (t.GetString() ?? "").Trim().TrimStart('v', 'V') : "";
            var html = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "";
            var notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            var pre = root.TryGetProperty("prerelease", out var p) && p.GetBoolean();
            var draft = root.TryGetProperty("draft", out var dr) && dr.GetBoolean();
            var assets = root.TryGetProperty("assets", out var a) ? a : default;
            string? assetUrl = null;
            var sumsUrl = "";
            if (assets.ValueKind == JsonValueKind.Array) assetUrl = PickWindowsAsset(assets, out sumsUrl);
            var has = !pre && !draft && tag.Length > 0 && !string.IsNullOrEmpty(assetUrl) && IsNewer(tag, current);
            var state = has ? "available" : "upToDate";
            if (!has && IsNewer(tag, current) && string.IsNullOrEmpty(assetUrl)) state = "error";
            var err = state == "error" ? $"最新版本 v{tag} 没有适用于 Windows x64 的安装包" : "";
            _mutate(u =>
            {
                u.CurrentVersion = current; u.LatestVersion = tag; u.HasUpdate = has; u.ReleaseUrl = html; u.Notes = notes;
                u.AssetName = has ? Path.GetFileName(new Uri(assetUrl!).LocalPath) : ""; u.AssetUrl = assetUrl ?? "";
                u.ChecksumsUrl = sumsUrl; u.State = state; u.CheckedAt = TimeUtil.NowMs(); u.CanRestart = false; u.Error = err; u.Detail = "";
            });
            if (state == "error") throw new InvalidOperationException(err);
        }
        catch (Exception ex)
        {
            var msg = "检查更新失败: " + NetUtil.ShortError(ex);
            _mutate(u => { u.State = "error"; u.Error = msg; u.CheckedAt = TimeUtil.NowMs(); });
            throw new InvalidOperationException(msg, ex);
        }
    }

    public async Task ApplyAsync(CancellationToken ct = default)
    {
        var st = _read();
        try
        {
            if (!st.HasUpdate || string.IsNullOrEmpty(st.AssetUrl)) throw new InvalidOperationException("当前没有可安装的更新，请先检查更新");
            _mutate(u => { u.State = "downloading"; u.Error = ""; u.Detail = "正在下载 " + u.AssetName; });
            var updates = Path.Combine(_getDataDir(), "updates");
            Directory.CreateDirectory(updates);
            var archive = Path.Combine(updates, st.AssetName);
            using var client = NetUtil.CreateFor(_getProxyUrl(), Timeout.InfiniteTimeSpan);
            using (var resp = await client.GetAsync(st.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                if (resp.StatusCode != System.Net.HttpStatusCode.OK) throw new HttpRequestException($"HTTP {(int)resp.StatusCode}");
                await using var input = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var output = new FileStream(archive, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, true);
                await input.CopyToAsync(output, ct).ConfigureAwait(false);
            }
            string sumsText;
            using (var sumsResp = await client.GetAsync(st.ChecksumsUrl, ct).ConfigureAwait(false))
            {
                if (sumsResp.StatusCode != System.Net.HttpStatusCode.OK) throw new HttpRequestException($"HTTP {(int)sumsResp.StatusCode}");
                sumsText = await sumsResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
            var want = FindChecksum(sumsText, st.AssetName) ?? throw new InvalidOperationException("SHA256SUMS.txt 中没有当前安装包的校验值，已中止更新");
            string got;
            await using (var fs = File.OpenRead(archive))
            {
                got = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false)).ToLowerInvariant();
            }
            if (!string.Equals(want, got, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"更新包 SHA-256 校验失败（期望 {want[..Math.Min(12, want.Length)]}…，实际 {got[..12]}…）");
            _mutate(u => { u.State = "installing"; u.Detail = "校验通过，正在替换程序"; });
            var exe = _getExe();
            var exeDir = Path.GetDirectoryName(exe) ?? throw new InvalidOperationException("无法确定程序目录");
            var staged = Path.Combine(exeDir, $".GitHubGreen.update-{TimeUtil.NowMs()}");
            string? entry = null;
            using (var zip = ZipFile.OpenRead(archive))
            {
                var targetBase = Path.GetFileName(exe);
                entry = zip.Entries.FirstOrDefault(e => string.Equals(Path.GetFileName(e.FullName), targetBase, StringComparison.OrdinalIgnoreCase))?.FullName
                    ?? zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))?.FullName;
                if (entry is null) throw new InvalidOperationException("更新包中未找到可执行文件");
                var zipEntry = zip.GetEntry(entry)!;
                zipEntry.ExtractToFile(staged, true);
            }
            try
            {
                var old = exe + ".old-" + TimeUtil.NowMs();
                File.Move(exe, old);
                try { File.Move(staged, exe); }
                catch
                {
                    try { File.Move(old, exe); } catch { }
                    throw;
                }
            }
            catch (Exception ex)
            {
                try { if (File.Exists(staged)) File.Delete(staged); } catch { }
                throw new InvalidOperationException("替换程序失败: " + ex.Message, ex);
            }
            try { File.Delete(archive); } catch { }
            _mutate(u =>
            {
                u.State = "installed"; u.CurrentVersion = AppInfo.Version; u.CanRestart = true;
                u.Detail = $"已安装 v{u.LatestVersion}，重启后生效"; u.Error = "";
            });
        }
        catch (Exception ex)
        {
            var msg = ex.Message;
            _mutate(u => { u.State = "error"; u.Error = msg; u.CanRestart = false; });
            throw new InvalidOperationException(msg, ex);
        }
    }

    public bool RelaunchAfterDelay()
    {
        var exe = _getExe();
        var script = $"timeout /t 2 /nobreak >NUL & start \"\" \"{exe.Replace("\"", "\"\"")}\"";
        var psi = new ProcessStartInfo("cmd.exe", $"/C {script}") { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        return Process.Start(psi) != null;
    }

    public static void CleanupOldExecutables(string exePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(exePath);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            foreach (var f in Directory.EnumerateFiles(dir, Path.GetFileName(exePath) + ".old-*"))
            {
                try { File.Delete(f); } catch { }
            }
            foreach (var f in Directory.EnumerateFiles(dir, ".GitHubGreen.update-*"))
            {
                try { File.Delete(f); } catch { }
            }
        }
        catch { }
    }
}
