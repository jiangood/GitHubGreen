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

