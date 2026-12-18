using System.IO;
using System.Net.Http;

namespace GitHubGreen.Core;

public sealed class UpdateService
{
    private readonly Func<string> _getDownloadDir;
    private readonly Action<Action<UpdateInfo>> _mutate;

    public UpdateService(Func<string> getDownloadDir, Action<Action<UpdateInfo>> mutate)
    {
        _getDownloadDir = getDownloadDir;
        _mutate = mutate;
    }

    public static bool IsNewer(string latest, string current) => NetUtil.VersionToNumber(latest) > NetUtil.VersionToNumber(current);

    public static string? PickWindowsAsset(JsonValue assets)
    {
        string? asset = null;
        foreach (var a in assets.Items)
        {
            var name = a.TryGetProperty("name", out var n) ? n.AsString() ?? "" : "";
            var url = a.TryGetProperty("browser_download_url", out var u) ? u.AsString() ?? "" : "";
            if (name.StartsWith("GitHubGreen-", StringComparison.OrdinalIgnoreCase)
                && name.EndsWith("-windows-amd64.zip", StringComparison.OrdinalIgnoreCase))
            {
                asset = url;
            }
        }
        return asset;
    }

    public static string? GetDownloadUrl(UpdateInfo? info)
    {
        if (info is null) return null;
        if (IsHttpUrl(info.AssetUrl)) return info.AssetUrl;
        if (IsHttpUrl(info.ReleaseUrl)) return info.ReleaseUrl;
        return null;
    }

    private static bool IsHttpUrl(string? url)
    {
        return !string.IsNullOrWhiteSpace(url)
            && Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
    }

    private static string FileNameFromUrl(string url)
    {
        try { return Path.GetFileName(new Uri(url).LocalPath); }
        catch { return ""; }
    }

    public async Task CheckAsync(CancellationToken ct = default)
    {
        var current = AppInfo.Version;
        _mutate(u =>
        {
            u.CurrentVersion = current; u.HasUpdate = false; u.LatestVersion = ""; u.ReleaseUrl = "";
            u.Notes = ""; u.AssetName = ""; u.AssetUrl = ""; u.DownloadedPath = ""; u.State = "checking"; u.Error = "";
        });
        try
        {
            using var client = NetUtil.CreateFor(null, Timeout.InfiniteTimeSpan);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(20000);
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{AppInfo.Repo}/releases/latest");
            req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            req.Headers.TryAddWithoutValidation("User-Agent", $"GitHubGreen/{current}");
            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            if (resp.StatusCode != System.Net.HttpStatusCode.OK) throw new HttpRequestException($"GitHub API HTTP {(int)resp.StatusCode}");
            var body = await Compat.WaitWithCancellationAsync(resp.Content.ReadAsStringAsync(), cts.Token).ConfigureAwait(false);
            var root = Json.Parse(body);
            var tag = root.TryGetProperty("tag_name", out var t) ? (t.AsString() ?? "").Trim().TrimStart('v', 'V') : "";
            var html = root.TryGetProperty("html_url", out var h) ? h.AsString() ?? "" : "";
            var notes = root.TryGetProperty("body", out var b) ? b.AsString() ?? "" : "";
            var pre = root.TryGetProperty("prerelease", out var p) && p.AsBool();
            var draft = root.TryGetProperty("draft", out var dr) && dr.AsBool();
            string? assetUrl = null;
            if (root.TryGetProperty("assets", out var assets) && assets.IsArray) assetUrl = PickWindowsAsset(assets);
            var has = !pre && !draft && tag.Length > 0 && !string.IsNullOrEmpty(assetUrl) && IsNewer(tag, current);
            var state = has ? "available" : "upToDate";
            if (!has && IsNewer(tag, current) && string.IsNullOrEmpty(assetUrl)) state = "error";
            var err = state == "error" ? $"最新版本 v{tag} 没有适用于 Windows x64 的安装包" : "";
            _mutate(u =>
            {
                u.CurrentVersion = current; u.LatestVersion = tag; u.HasUpdate = has; u.ReleaseUrl = html; u.Notes = notes;
                u.AssetName = has ? FileNameFromUrl(assetUrl!) : ""; u.AssetUrl = has ? assetUrl! : "";
                u.DownloadedPath = ""; u.State = state; u.CheckedAt = TimeUtil.NowMs(); u.Error = err;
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

    public async Task<string> DownloadAsync(UpdateInfo info, Action<long, long>? progress = null, CancellationToken ct = default)
    {
        if (info is null) throw new ArgumentNullException(nameof(info));
        if (!info.HasUpdate || !IsHttpUrl(info.AssetUrl))
            throw new InvalidOperationException("当前没有可下载的更新包，请先检查更新");
        var dir = _getDownloadDir();
        if (string.IsNullOrWhiteSpace(dir)) throw new InvalidOperationException("无法确定下载目录");
        Directory.CreateDirectory(dir);
        var name = Path.GetFileName(string.IsNullOrWhiteSpace(info.AssetName) ? FileNameFromUrl(info.AssetUrl) : info.AssetName);
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("无法确定更新包文件名");
        if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Windows 更新仅支持 zip 格式的安装包");
        var target = Path.Combine(dir, name);
        var part = target + ".part";
        try
        {
            _mutate(u => u.DownloadedPath = "");
            using var client = NetUtil.CreateFor(null, Timeout.InfiniteTimeSpan);
            using var resp = await client.GetAsync(info.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (resp.StatusCode != System.Net.HttpStatusCode.OK) throw new HttpRequestException($"HTTP {(int)resp.StatusCode}");
            var total = resp.Content.Headers.ContentLength ?? 0;
            using (var input = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
            using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, true))
            {
                var buffer = new byte[64 * 1024];
                long done = 0;
                int lastPct = -1;
                while (true)
                {
                    var n = await input.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
                    if (n <= 0) break;
                    await output.WriteAsync(buffer, 0, n, ct).ConfigureAwait(false);
                    done += n;
                    var pct = total > 0 ? (int)Math.Min(100, done * 100 / total) : -1;
                    if (pct != lastPct)
                    {
                        lastPct = pct;
                        progress?.Invoke(done, total);
                    }
                }
            }
            Compat.MoveReplace(part, target);
            _mutate(u => u.DownloadedPath = target);
            return target;
        }
        catch
        {
            try { if (File.Exists(part)) File.Delete(part); } catch { }
            throw;
        }
    }
}
