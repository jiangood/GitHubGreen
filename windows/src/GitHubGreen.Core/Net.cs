using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Text;

namespace GitHubGreen.Core;

public static class NetUtil
{
    public static readonly HttpClient Shared = CreateClient(Timeout.InfiniteTimeSpan);

    public static HttpClient CreateClient(TimeSpan timeout, string? proxyUrl = null)
    {
#if NETFRAMEWORK
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
        };
#else
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(8),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
        };
#endif
        if (!string.IsNullOrWhiteSpace(proxyUrl))
        {
            handler.Proxy = new WebProxy(proxyUrl);
            handler.UseProxy = true;
        }
        return new HttpClient(handler) { Timeout = timeout };
    }

    public static HttpClient CreateFor(string? proxyUrl, TimeSpan timeout)
    {
        // Always return a caller-owned client so `using var client = ...` never
        // disposes the shared client used by the scanner and download manager.
        return CreateClient(timeout, proxyUrl);
    }

    public static bool IsIpv4(string value)
    {
        var parts = value.Split('.');
        if (parts.Length != 4) return false;
        foreach (var p in parts)
        {
            if (p.Length == 0 || p.Length > 3 || !int.TryParse(p, out var n) || n < 0 || n > 255) return false;
        }
        return true;
    }

    public static string ShortError(Exception? ex)
    {
        if (ex is null) return "";
        if (ex is OperationCanceledException or TimeoutException) return "连接超时";
        if (ex is System.Security.Authentication.AuthenticationException) return "TLS 证书校验失败";
        if (ex is System.Net.Sockets.SocketException se)
        {
            return se.SocketErrorCode switch
            {
                System.Net.Sockets.SocketError.TimedOut => "连接超时",
                System.Net.Sockets.SocketError.ConnectionRefused => "连接被拒绝",
                System.Net.Sockets.SocketError.HostNotFound or System.Net.Sockets.SocketError.NoData => "域名解析失败",
                System.Net.Sockets.SocketError.NetworkUnreachable or System.Net.Sockets.SocketError.HostUnreachable => "网络不可达",
                System.Net.Sockets.SocketError.ConnectionReset => "连接被重置",
                _ => se.Message,
            };
        }
        var msg = ex.InnerException?.Message ?? ex.Message;
        if (string.IsNullOrWhiteSpace(msg)) msg = ex.GetType().Name;
        var lower = msg.ToLowerInvariant();
        if (lower.Contains("timeout") || lower.Contains("timed out") || lower.Contains("canceled")) return "连接超时";
        if (lower.Contains("refused")) return "连接被拒绝";
        if (lower.Contains("reset")) return "连接被重置";
        if (lower.Contains("certificate") || lower.Contains("ssl") || lower.Contains("x509")) return "TLS 证书校验失败";
        if (lower.Contains("name or service") || lower.Contains("no such host")) return "域名解析失败";
        return msg.Length > 70 ? msg.Substring(0, 70) + "…" : msg;
    }

    public static async Task<string?> GetTextAsync(HttpClient client, string url, int maxBytes, int timeoutMs = 6000, string? accept = null, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", $"GitHubGreen/{AppInfo.Version} Windows");
        if (accept != null) req.Headers.TryAddWithoutValidation("Accept", accept);
        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        if (resp.StatusCode != HttpStatusCode.OK) throw new HttpRequestException($"HTTP {(int)resp.StatusCode}");
        using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buf = new byte[16 * 1024];
        int total = 0;
        while (true)
        {
            var n = await stream.ReadAsync(buf, 0, buf.Length, cts.Token).ConfigureAwait(false);
            if (n <= 0) break;
            total += n;
            if (total > maxBytes) throw new IOException("响应内容过大");
            ms.Write(buf, 0, n);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public static long VersionToNumber(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return 0;
        v = v!.Trim().TrimStart('v', 'V');
        var cut = v.IndexOfAny(new[] { '-', '+' });
        if (cut >= 0) v = v.Substring(0, cut);
        var parts = v.Split('.');
        long N(int i) => i < parts.Length && int.TryParse(parts[i], out var n) ? n : 0;
        return N(0) * 1000000L + N(1) * 1000L + N(2);
    }
}

public static class MirrorLogic
{
    public const string TestUrl = "https://github.com/octocat/Hello-World/archive/refs/heads/master.zip";

    public static readonly (string Id, string Name, string Template)[] Builtins =
    {
        ("gh-proxy-org", "gh-proxy.org", "https://gh-proxy.org/{url}"),
        ("gh-proxy-com", "gh-proxy.com", "https://gh-proxy.com/{url}"),
        ("ghproxy-vip", "ghproxy.vip", "https://ghproxy.vip/{url}"),
        ("ghproxy-net", "ghproxy.net", "https://ghproxy.net/{url}"),
        ("ghfast-top", "ghfast.top", "https://ghfast.top/{url}"),
    };

    public static string NormalizeTemplate(string rawInput)
    {
        var raw = rawInput.Trim();
        if (raw.Length == 0) throw new ArgumentException("镜像地址为空");
        if (!raw.Contains("{url}")) raw = raw.TrimEnd('/') + "/{url}";
        if (raw.Any(char.IsWhiteSpace)) throw new ArgumentException("镜像地址不能包含空白字符");
        var sample = raw.Replace("{url}", TestUrl);
        if (!Uri.TryCreate(sample, UriKind.Absolute, out var uri)) throw new ArgumentException($"无效的镜像地址: {raw}");
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) throw new ArgumentException("镜像地址必须以 http:// 或 https:// 开头");
        if (!string.IsNullOrEmpty(uri.UserInfo)) throw new ArgumentException("镜像地址不能包含账号或 Token");
        return raw;
    }

    public static List<Mirror> BuildMirrors(IEnumerable<string> custom, IEnumerable<Mirror> previous)
    {
        var cache = new Dictionary<string, Mirror>();
        foreach (var m in previous) cache[$"{m.Id}|{m.Template}"] = m;
        var list = new List<Mirror>();
        foreach (var def in Builtins)
        {
            cache.TryGetValue($"{def.Id}|{def.Template}", out var c);
            list.Add(new Mirror
            {
                Id = def.Id, Name = def.Name, Template = def.Template, Builtin = true,
                Ok = c?.Ok ?? false, LatencyMs = c?.LatencyMs ?? 0, TestedAt = c?.TestedAt ?? 0, Error = c?.Error ?? "",
            });
        }
        var seen = new HashSet<string>();
        int idx = 0;
        foreach (var raw in custom)
        {
            string tpl;
            try { tpl = NormalizeTemplate(raw); } catch { continue; }
            if (!seen.Add(tpl)) continue;
            idx++;
            var id = $"custom-{idx}";
            var host = Uri.TryCreate(tpl.Replace("{url}", ""), UriKind.Absolute, out var u) ? u.Host : "";
            cache.TryGetValue($"{id}|{tpl}", out var c);
            list.Add(new Mirror
            {
                Id = id, Name = string.IsNullOrEmpty(host) ? "自定义镜像" : host, Template = tpl, Builtin = false,
                Ok = c?.Ok ?? false, LatencyMs = c?.LatencyMs ?? 0, TestedAt = c?.TestedAt ?? 0, Error = c?.Error ?? "",
            });
        }
        return Sort(list);
    }

    public static List<Mirror> Sort(IEnumerable<Mirror> mirrors) => mirrors
        .OrderByDescending(m => m.Ok).ThenBy(m => m.Ok ? m.LatencyMs : long.MaxValue).ToList();

    public static async Task<List<Mirror>> CheckMirrorsAsync(IEnumerable<Mirror> mirrors, HttpClient? client = null, CancellationToken ct = default)
    {
        var list = mirrors.ToList();
        client ??= NetUtil.Shared;
        var tasks = list.Select(async m =>
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(9000);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var target = m.Template.Replace("{url}", TestUrl);
                using var req = new HttpRequestMessage(HttpMethod.Get, target);
                req.Headers.TryAddWithoutValidation("Range", "bytes=0-1023");
                req.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
                req.Headers.TryAddWithoutValidation("User-Agent", $"GitHubGreen/{AppInfo.Version} Windows");
                using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                if (resp.StatusCode != HttpStatusCode.OK && resp.StatusCode != HttpStatusCode.PartialContent)
                    throw new HttpRequestException($"HTTP {(int)resp.StatusCode}");
                using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
                var buf = new byte[1024];
                int n = 0;
                while (n < buf.Length)
                {
                    var r = await stream.ReadAsync(buf, n, buf.Length - n, cts.Token).ConfigureAwait(false);
                    if (r <= 0) break;
                    n += r;
                }
                if (n < 4 || buf[0] != (byte)'P' || buf[1] != (byte)'K') throw new IOException("返回内容不是有效的 ZIP 文件");
                return new Mirror
                {
                    Id = m.Id, Name = m.Name, Template = m.Template, Builtin = m.Builtin, Ok = true,
                    LatencyMs = Math.Max(1, sw.ElapsedMilliseconds), TestedAt = TimeUtil.NowMs(), Error = "",
                };
            }
            catch (Exception ex)
            {
                return new Mirror
                {
                    Id = m.Id, Name = m.Name, Template = m.Template, Builtin = m.Builtin, Ok = false,
                    LatencyMs = 0, TestedAt = TimeUtil.NowMs(), Error = NetUtil.ShortError(ex),
                };
            }
        });
        return Sort(await Task.WhenAll(tasks).ConfigureAwait(false));
    }

    public static bool IsGitHubHost(string host)
    {
        host = host.ToLowerInvariant().TrimEnd('.');
        return host == "github.com" || host == "www.github.com" || host.EndsWith(".github.com") || host.EndsWith(".githubusercontent.com");
    }

    public static string NormalizeUserUrl(string rawInput)
    {
        var raw = rawInput.Trim().Trim('"', '\'');
        if (raw.Length == 0) throw new ArgumentException("请输入 GitHub 链接");
        if (!raw.Contains("://")) raw = "https://" + raw;
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host)) throw new ArgumentException("链接格式不正确");
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) throw new ArgumentException("仅支持 http/https 链接");
        if (!string.IsNullOrEmpty(uri.UserInfo)) throw new ArgumentException("请勿在链接中包含账号或 Token");
        return uri.AbsoluteUri;
    }

    public static ConvertResult ConvertUrl(string rawInput, IReadOnlyList<Mirror> mirrors)
    {
        var canonical = NormalizeUserUrl(rawInput);
        var uri = new Uri(canonical);
        var host = uri.Host.ToLowerInvariant();
        var isGh = IsGitHubHost(host);
        var result = new ConvertResult { Input = canonical, TargetHost = host, IsGitHub = isGh };
        if (isGh)
        {
            foreach (var m in mirrors)
            {
                result.Candidates.Add(new ConvertCandidate
                {
                    MirrorId = m.Id, Name = m.Name + (m.Builtin ? "" : " · 自定义"), Url = m.Template.Replace("{url}", canonical),
                    Available = m.Ok, LatencyMs = m.LatencyMs, Error = m.Error, Direct = false,
                });
            }
        }
        result.Candidates.Add(new ConvertCandidate { MirrorId = "direct", Name = "GitHub 直连", Url = canonical, Available = true, Direct = true });
        var rec = result.Candidates.FindIndex(c => !c.Direct && c.Available);
        result.Recommended = rec >= 0 ? rec : result.Candidates.Count - 1;
        return result;
    }

}
