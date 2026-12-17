using System.IO;
using System.Net.Http;

namespace GitHubGreen.Core;

public sealed class UpdateService
{
    private readonly Action<Action<UpdateInfo>> _mutate;

    public UpdateService(Action<Action<UpdateInfo>> mutate)
    {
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
            if (name.StartsWith("GitHubGreen-") && name.EndsWith("-windows-amd64.zip")) asset = url;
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
            u.Notes = ""; u.AssetName = ""; u.AssetUrl = ""; u.State = "checking"; u.Error = "";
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
                u.State = state; u.CheckedAt = TimeUtil.NowMs(); u.Error = err;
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
}
