using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;

namespace GitHubGreen.Core;

/// <summary>Local HTTP CONNECT proxy that dials optimized GitHub IPs with preflight and fallback.</summary>
public sealed class ProxyServer : IDisposable
{
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private readonly ConcurrentDictionary<TcpClient, byte> _clients = new();
    private readonly object _gate = new();
    private Dictionary<string, List<string>> _ips = new();
    private readonly Dictionary<string, DateTime> _bad = new();
    private readonly Dictionary<string, DateTime> _good = new();

    private long _total, _active, _bytesUp, _bytesDown;
    private bool _running;
    private int _port;
    private long _since;

    public bool Running { get { lock (_gate) return _running; } }
    public int Port { get { lock (_gate) return _port; } }
    public string Addr => $"127.0.0.1:{Port}";

    public void UpdateIps(Dictionary<string, List<string>> ips)
    {
        var clean = new Dictionary<string, List<string>>();
        foreach (var pair in ips)
        {
            var h = NormalizeHost(pair.Key);
            var dedup = pair.Value.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            if (h.Length > 0 && dedup.Count > 0) clean[h] = dedup;
        }
        lock (_gate)
        {
            _ips = clean;
            _bad.Clear();
            _good.Clear();
        }
    }

    public bool Start(int port, Dictionary<string, List<string>> ips)
    {
        if (port < 1024 || port > 65535) throw new ArgumentException($"代理端口 {port} 无效，请使用 1024–65535");
        Stop();
        UpdateIps(ips);
        var listener = new TcpListener(IPAddress.Loopback, port);
        try { listener.Start(64); }
        catch (SocketException ex) { throw new InvalidOperationException($"无法监听 127.0.0.1:{port}（端口可能已被占用）: {ex.Message}", ex); }
        lock (_gate)
        {
            _listener = listener;
            _cts = new CancellationTokenSource();
            _port = port;
            _running = true;
            _since = TimeUtil.NowMs();
            _total = _active = _bytesUp = _bytesDown = 0;
            _acceptTask = AcceptLoopAsync(listener, _cts.Token);
        }
        return true;
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        TcpListener? listener;
        Task? acceptTask;
        lock (_gate)
        {
            if (!_running) return;
            _running = false;
            cts = _cts; listener = _listener; acceptTask = _acceptTask;
            _cts = null; _listener = null; _acceptTask = null;
        }
        try { cts?.Cancel(); } catch { }
        try { listener?.Stop(); } catch { }
        foreach (var c in _clients.Keys) { try { c.Close(); } catch { } }
        _clients.Clear();
        try { acceptTask?.Wait(1500); } catch { }
        cts?.Dispose();
    }

    public ProxyInfo Snapshot()
    {
        lock (_gate)
        {
            if (!_running) return new ProxyInfo { Running = false };
            return new ProxyInfo
            {
                Running = true, Addr = $"127.0.0.1:{_port}", PacUrl = $"http://127.0.0.1:{_port}/pac",
                Active = Interlocked.Read(ref _active), Total = Interlocked.Read(ref _total), Requests = 0,
                BytesUp = Interlocked.Read(ref _bytesUp), BytesDown = Interlocked.Read(ref _bytesDown), Since = _since,
            };
        }
    }

    private static string NormalizeHost(string host) => host.Trim().ToLowerInvariant().Trim('[', ']').TrimEnd('.');

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await Compat.AcceptTcpClientAsync(listener, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { if (ct.IsCancellationRequested) break; continue; }
            _clients[client] = 1;
            Interlocked.Increment(ref _total);
            Interlocked.Increment(ref _active);
            _ = Task.Run(async () =>
            {
                try { await HandleClientAsync(client, ct).ConfigureAwait(false); }
                catch { /* client errors are expected */ }
                finally
                {
                    _clients.TryRemove(client, out _);
                    Interlocked.Decrement(ref _active);
                    try { client.Close(); } catch { }
                }
            }, CancellationToken.None);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using var _ = client;
        var stream = client.GetStream();
        var header = await ReadHeadersAsync(stream, ct).ConfigureAwait(false);
        if (header is null) return;
        var nl = header.IndexOf("\r\n", StringComparison.Ordinal);
        var firstLine = nl >= 0 ? header.Substring(0, nl) : header;
        var parts = firstLine.Split(' ');
        if (parts.Length < 2) return;
        var method = parts[0].ToUpperInvariant();
        var target = parts[1];

        if (method == "GET")
        {
            var path = target;
            if (Uri.TryCreate(target, UriKind.Absolute, out var u)) path = u.AbsolutePath;
            if (path == "/pac")
            {
                var pac = BuildPac();
                var body = Encoding.UTF8.GetBytes(pac);
                var resp = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/x-ns-proxy-autoconfig; charset=utf-8\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(resp, 0, resp.Length, ct).ConfigureAwait(false);
                await stream.WriteAsync(body, 0, body.Length, ct).ConfigureAwait(false);
                return;
            }
            var err = Encoding.UTF8.GetBytes("HTTP/1.1 400 Bad Request\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: 75\r\nConnection: close\r\n\r\nGitHubGreen proxy supports HTTPS CONNECT tunnels and the /pac endpoint only.");
            await stream.WriteAsync(err, 0, err.Length, ct).ConfigureAwait(false);
            return;
        }
        if (method != "CONNECT")
        {
            var err = Encoding.ASCII.GetBytes("HTTP/1.1 405 Method Not Allowed\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(err, 0, err.Length, ct).ConfigureAwait(false);
            return;
        }

        var hostPort = target;
        if (hostPort.IndexOf(':') < 0) hostPort += ":443";
        var idx = hostPort.LastIndexOf(':');
        var host = NormalizeHost(hostPort.Substring(0, idx));
        var portStr = hostPort.Substring(idx + 1);
        if (!int.TryParse(portStr, out var port) || port < 1 || port > 65535 || host.Length == 0)
        {
            var bad = Encoding.ASCII.GetBytes("HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(bad, 0, bad.Length, ct).ConfigureAwait(false);
            return;
        }

        TcpClient upstream;
        try { upstream = await DialConnectAsync(host, port, ct).ConfigureAwait(false); }
        catch
        {
            var bad = Encoding.ASCII.GetBytes("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            try { await stream.WriteAsync(bad, 0, bad.Length, ct).ConfigureAwait(false); } catch { }
            return;
        }
        using (upstream)
        {
            var ok = Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\nProxy-Agent: GitHubGreen\r\n\r\n");
            await stream.WriteAsync(ok, 0, ok.Length, ct).ConfigureAwait(false);
            var upStream = upstream.GetStream();
            var c2u = RelayAsync(stream, upStream, true, ct);
            var u2c = RelayAsync(upStream, stream, false, ct);
            var first = await Task.WhenAny(c2u, u2c).ConfigureAwait(false);
            await Task.WhenAny(Task.WhenAll(c2u, u2c), Task.Delay(3000, CancellationToken.None)).ConfigureAwait(false);
            try { upstream.Client.Shutdown(SocketShutdown.Both); } catch { }
            try { client.Client.Shutdown(SocketShutdown.Both); } catch { }
        }
    }

    private async Task RelayAsync(NetworkStream from, NetworkStream to, bool up, CancellationToken ct)
    {
        var buf = new byte[32 * 1024];
        try
        {
            while (true)
            {
                var n = await from.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false);
                if (n <= 0) break;
                await to.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
                if (up) Interlocked.Add(ref _bytesUp, n); else Interlocked.Add(ref _bytesDown, n);
            }
        }
        catch { /* connection closed */ }
    }

    private async Task<string?> ReadHeadersAsync(NetworkStream stream, CancellationToken ct)
    {
        var data = new List<byte>(1024);
        var one = new byte[1];
        while (data.Count < 32768)
        {
            int n;
            try { n = await stream.ReadAsync(one, 0, 1, ct).ConfigureAwait(false); } catch { return null; }
            if (n <= 0) return null;
            data.Add(one[0]);
            int c = data.Count;
            if (c >= 4 && data[c - 4] == '\r' && data[c - 3] == '\n' && data[c - 2] == '\r' && data[c - 1] == '\n')
                return Encoding.ASCII.GetString(data.ToArray());
        }
        return null;
    }

    private async Task<TcpClient> DialConnectAsync(string host, int port, CancellationToken ct)
    {
        List<string> ips;
        bool hasIps;
        lock (_gate)
        {
            hasIps = _ips.TryGetValue(host, out ips!) && ips.Count > 0;
            if (!hasIps) ips = new List<string>();
        }
        if (!hasIps || port != 443)
            return await DialHostAsync(host, port, ct).ConfigureAwait(false);

        foreach (var ip in ips)
        {
            if (IsBad(host, ip)) continue;
            if (!IsGood(host, ip))
            {
                if (!await PreflightAsync(host, ip, ct).ConfigureAwait(false))
                {
                    MarkBad(host, ip);
                    continue;
                }
                MarkGood(host, ip);
            }
            if (await DialIpAsync(ip, port, 3500, ct).ConfigureAwait(false) is { } conn) return conn;
            MarkBad(host, ip);
        }
        lock (_gate) { foreach (var ip in ips) { _bad.Remove($"{host}|{ip}"); _good.Remove($"{host}|{ip}"); } }
        return await DialSystemAsync(host, port, ct).ConfigureAwait(false);
    }

    private async Task<TcpClient> DialHostAsync(string host, int port, CancellationToken ct)
    {
        List<string> ips;
        lock (_gate) ips = _ips.TryGetValue(host, out var l) ? l.ToList() : new List<string>();
        foreach (var ip in ips)
        {
            if (IsBad(host, ip)) continue;
            if (await DialIpAsync(ip, port, 3500, ct).ConfigureAwait(false) is { } conn) return conn;
            MarkBad(host, ip);
        }
        return await DialSystemAsync(host, port, ct).ConfigureAwait(false);
    }

    private static async Task<TcpClient?> DialIpAsync(string ip, int port, int timeoutMs, CancellationToken ct)
    {
        var client = new TcpClient();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            await Compat.ConnectAsync(client, ip, port, cts.Token).ConfigureAwait(false);
            return client;
        }
        catch { client.Dispose(); return null; }
    }

    private static async Task<TcpClient> DialSystemAsync(string host, int port, CancellationToken ct)
    {
        var client = new TcpClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(10000);
        await Compat.ConnectAsync(client, host, port, cts.Token).ConfigureAwait(false);
        return client;
    }

    private static async Task<bool> PreflightAsync(string host, string ip, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(4200);
        using var tcp = new TcpClient();
        try
        {
            await Compat.ConnectAsync(tcp, ip, 443, cts.Token).ConfigureAwait(false);
            using var ssl = new SslStream(tcp.GetStream(), false);
            await Compat.AuthenticateTlsAsync(ssl, host, false, cts.Token).ConfigureAwait(false);
            var req = $"GET / HTTP/1.1\r\nHost: {host}\r\nUser-Agent: GitHubGreen/{AppInfo.Version} Windows\r\nAccept-Encoding: identity\r\nRange: bytes=0-1023\r\nConnection: close\r\n\r\n";
            var reqBytes = Encoding.ASCII.GetBytes(req);
            await ssl.WriteAsync(reqBytes, 0, reqBytes.Length, cts.Token).ConfigureAwait(false);
            await ssl.FlushAsync(cts.Token).ConfigureAwait(false);
            var buf = new byte[1024];
            var line = new StringBuilder();
            while (line.Length < 400)
            {
                var n = await ssl.ReadAsync(buf, 0, buf.Length, cts.Token).ConfigureAwait(false);
                if (n <= 0) break;
                for (int i = 0; i < n; i++)
                {
                    if (buf[i] == (byte)'\n')
                    {
                        var parts = line.ToString().Split(' ');
                        return parts.Length >= 2 && int.TryParse(parts[1], out var status)
                            && status is >= 200 and < 500 and not 429;
                    }
                    if (buf[i] != (byte)'\r') line.Append((char)buf[i]);
                }
            }
            return false;
        }
        catch { return false; }
    }

    private bool IsBad(string host, string ip) { lock (_gate) { if (_bad.TryGetValue($"{host}|{ip}", out var until)) { if (DateTime.UtcNow < until) return true; _bad.Remove($"{host}|{ip}"); } return false; } }
    private bool IsGood(string host, string ip) { lock (_gate) { if (_good.TryGetValue($"{host}|{ip}", out var until)) { if (DateTime.UtcNow < until) return true; _good.Remove($"{host}|{ip}"); } return false; } }
    private void MarkBad(string host, string ip) { lock (_gate) { _bad[$"{host}|{ip}"] = DateTime.UtcNow.AddSeconds(30); _good.Remove($"{host}|{ip}"); } }
    private void MarkGood(string host, string ip) { lock (_gate) { _good[$"{host}|{ip}"] = DateTime.UtcNow.AddSeconds(90); _bad.Remove($"{host}|{ip}"); } }

    private string BuildPac()
    {
        var port = Port;
        return "// GitHubGreen PAC - only GitHub traffic uses the local accelerator.\n" +
               "function FindProxyForURL(url, host) {\n" +
               "  host = host.toLowerCase();\n" +
               "  var domains = [\"github.com\", \"githubusercontent.com\", \"githubassets.com\"];\n" +
               $"  var proxy = \"PROXY 127.0.0.1:{port}; DIRECT\";\n" +
               "  for (var i = 0; i < domains.length; i++) {\n" +
               "    var d = domains[i];\n" +
               "    if (host === d || dnsDomainIs(host, \".\" + d)) return proxy;\n" +
               "  }\n" +
               "  return \"DIRECT\";\n" +
               "}\n";
    }

    public void Dispose() => Stop();
}
