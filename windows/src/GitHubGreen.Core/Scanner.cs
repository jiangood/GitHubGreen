using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;

namespace GitHubGreen.Core;

public static class Scanner
{
    public static readonly string[] CoreDomains =
    {
        "github.com", "api.github.com", "raw.githubusercontent.com", "gist.githubusercontent.com",
        "codeload.github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com",
        "github.githubassets.com", "avatars.githubusercontent.com", "camo.githubusercontent.com",
        "user-images.githubusercontent.com", "github.blog",
    };

    private static readonly (string Name, string Url)[] HostsSources =
    {
        ("GitHub520 · jsDelivr", "https://cdn.jsdelivr.net/gh/521xueweihan/GitHub520@main/hosts"),
        ("GitHub520 · Fastly", "https://fastly.jsdelivr.net/gh/521xueweihan/GitHub520@main/hosts"),
        ("GitHub520 · gh-proxy.org", "https://gh-proxy.org/https://raw.githubusercontent.com/521xueweihan/GitHub520/main/hosts"),
        ("GitHub520 · gh-proxy.com", "https://gh-proxy.com/https://raw.githubusercontent.com/521xueweihan/GitHub520/main/hosts"),
    };

    private static readonly (string Name, string Template)[] DohSources =
    {
        ("AliDNS", "https://dns.alidns.com/resolve?name={0}&type=A"),
        ("DNSPod", "https://doh.pub/dns-query?name={0}&type=A"),
        ("Cloudflare", "https://cloudflare-dns.com/dns-query?name={0}&type=A"),
        ("Google", "https://dns.google/resolve?name={0}&type=A"),
    };

    private static readonly Dictionary<string, string[]> Seeds = new()
    {
        ["github.com"] = new[] { "140.82.112.3", "140.82.113.3", "140.82.114.3", "140.82.116.3", "20.27.177.113", "20.200.245.247", "20.201.28.151", "20.26.156.215", "20.29.134.23", "20.87.245.0" },
        ["api.github.com"] = new[] { "140.82.112.6", "140.82.113.6", "140.82.114.6", "140.82.116.6", "20.200.245.245" },
        ["codeload.github.com"] = new[] { "140.82.112.9", "140.82.113.9", "140.82.114.9", "140.82.116.9" },
    };

    private sealed class Cand { public string Ip = ""; public HashSet<string> Sources = new(); }
    private sealed record Probe(string Domain, string Ip, List<string> Sources, bool Ok, long Ms, string Err);
    private sealed record Val(string Domain, string Ip, bool Ok, string Err);

    private static int SourcePriority(string name) => name switch
    {
        _ when name.StartsWith("GitHub520") => 0,
        "已知节点" => 1,
        "AliDNS" => 2,
        "DNSPod" => 3,
        "本机 DNS" => 4,
        "Cloudflare" => 5,
        "Google" => 6,
        _ => 7,
    };

    private static void AddCandidate(Dictionary<string, List<Cand>> cands, object gate, string domain, string rawIp, string source)
    {
        var ip = rawIp.Trim();
        if (!NetUtil.IsIpv4(ip)) return;
        lock (gate)
        {
            if (!cands.TryGetValue(domain, out var list)) return;
            var existing = list.FirstOrDefault(c => c.Ip == ip);
            if (existing != null) { existing.Sources.Add(source); return; }
            if (list.Count >= 32) return;
            var c = new Cand { Ip = ip };
            c.Sources.Add(source);
            list.Add(c);
        }
    }

    private static Dictionary<string, List<string>> ParseHostsText(string text)
    {
        var map = new Dictionary<string, List<string>>();
        foreach (var rawLine in text.Split('\n'))
        {
            var hash = rawLine.IndexOf('#');
            var line = (hash >= 0 ? rawLine[..hash] : rawLine).Trim();
            if (line.Length == 0) continue;
            var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 2 || !NetUtil.IsIpv4(fields[0])) continue;
            for (int i = 1; i < fields.Length; i++)
            {
                var host = fields[i].ToLowerInvariant().TrimEnd('.');
                if (host.Length == 0) continue;
                if (!map.TryGetValue(host, out var list)) map[host] = list = new List<string>();
                if (!list.Contains(fields[0])) list.Add(fields[0]);
            }
        }
        return map;
    }

    private static async Task<(bool ok, long ms, string err)> TlsProbeAsync(string domain, string ip, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        using var tcp = new TcpClient();
        try
        {
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                connectCts.CancelAfter(2300);
                await tcp.ConnectAsync(ip, 443, connectCts.Token).ConfigureAwait(false);
            }
            using var ssl = new SslStream(tcp.GetStream(), false);
            using var hsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hsCts.CancelAfter(2500);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = domain,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck,
            }, hsCts.Token).ConfigureAwait(false);
            return (true, Math.Max(1, sw.ElapsedMilliseconds), "");
        }
        catch (Exception ex)
        {
            return (false, 0, NetUtil.ShortError(ex));
        }
    }

    private static async Task<(bool ok, string err)> HttpsValidateAsync(string domain, string ip, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(4000);
        using var tcp = new TcpClient();
        try
        {
            await tcp.ConnectAsync(ip, 443, cts.Token).ConfigureAwait(false);
            using var ssl = new SslStream(tcp.GetStream(), false);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = domain,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck,
            }, cts.Token).ConfigureAwait(false);
            var req = $"GET / HTTP/1.1\r\nHost: {domain}\r\nUser-Agent: GitHubGreen/{AppInfo.Version} Windows\r\nAccept-Encoding: identity\r\nRange: bytes=0-1023\r\nConnection: close\r\n\r\n";
            await ssl.WriteAsync(Encoding.ASCII.GetBytes(req), cts.Token).ConfigureAwait(false);
            await ssl.FlushAsync(cts.Token).ConfigureAwait(false);
            var buf = new byte[512];
            var line = new StringBuilder();
            while (line.Length < 400)
            {
                var n = await ssl.ReadAsync(buf, cts.Token).ConfigureAwait(false);
                if (n <= 0) break;
                for (int i = 0; i < n; i++)
                {
                    if (buf[i] == (byte)'\n') goto done;
                    if (buf[i] != (byte)'\r') line.Append((char)buf[i]);
                }
            }
            done:
            var parts = line.ToString().Split(' ');
            if (parts.Length < 2 || !int.TryParse(parts[1], out var code)) return (false, "无效 HTTP 响应");
            return code is >= 200 and < 500 and not 429 ? (true, "") : (false, $"HTTPS 状态 {code}");
        }
        catch (Exception ex)
        {
            return (false, NetUtil.ShortError(ex));
        }
    }

    public static async Task<ScanResult> RunAsync(CancellationToken ct = default)
    {
        var started = Stopwatch.StartNew();
        var cands = CoreDomains.ToDictionary(d => d, _ => new List<Cand>());
        var gate = new object();
        foreach (var (domain, ips) in Seeds)
            foreach (var ip in ips) AddCandidate(cands, gate, domain, ip, "已知节点");

        var dohCounts = new Dictionary<string, int>();
        var dohErrors = new Dictionary<string, string>();
        var localCount = 0;
        var metaGate = new object();

        var collectTasks = new List<Task>();
        foreach (var (name, url) in HostsSources)
        {
            collectTasks.Add(Task.Run(async () =>
            {
                try
                {
                    var text = await NetUtil.GetTextAsync(NetUtil.Shared, url, 2 << 20, 6000, null, ct).ConfigureAwait(false) ?? "";
                    var parsed = ParseHostsText(text);
                    foreach (var (host, ips) in parsed)
                        foreach (var ip in ips) AddCandidate(cands, gate, host, ip, "GitHub520");
                }
                catch { /* source failure is expected on some networks */ }
            }, ct));
        }
        foreach (var (name, template) in DohSources)
        {
            foreach (var domain in CoreDomains)
            {
                var d = domain;
                collectTasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        var url = string.Format(template, Uri.EscapeDataString(d));
                        var body = await NetUtil.GetTextAsync(NetUtil.Shared, url, 1 << 20, 4500, "application/dns-json", ct).ConfigureAwait(false) ?? "";
                        using var doc = JsonDocument.Parse(body);
                        if (doc.RootElement.TryGetProperty("Status", out var st) && st.GetInt32() != 0) throw new IOException($"DoH 状态码 {st.GetInt32()}");
                        if (!doc.RootElement.TryGetProperty("Answer", out var answers) || answers.ValueKind != JsonValueKind.Array) throw new IOException("没有 A 记录");
                        var count = 0;
                        foreach (var ans in answers.EnumerateArray())
                        {
                            if (!ans.TryGetProperty("type", out var t) || t.GetInt32() != 1) continue;
                            var data = ans.TryGetProperty("data", out var dv) ? dv.GetString() ?? "" : "";
                            if (!NetUtil.IsIpv4(data)) continue;
                            AddCandidate(cands, gate, d, data, name);
                            count++;
                        }
                        if (count == 0) throw new IOException("没有 A 记录");
                        lock (metaGate) { dohCounts[name] = dohCounts.GetValueOrDefault(name) + count; }
                    }
                    catch (Exception ex)
                    {
                        lock (metaGate) { if (!dohErrors.ContainsKey(name)) dohErrors[name] = NetUtil.ShortError(ex); }
                    }
                }, ct));
            }
        }
        foreach (var domain in CoreDomains)
        {
            var d = domain;
            collectTasks.Add(Task.Run(async () =>
            {
                try
                {
                    var addrs = await Dns.GetHostAddressesAsync(d, ct).ConfigureAwait(false);
                    var ips = addrs.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).Where(NetUtil.IsIpv4).ToList();
                    foreach (var ip in ips) AddCandidate(cands, gate, d, ip, "本机 DNS");
                    lock (metaGate) { localCount += ips.Count; }
                }
                catch { /* ignore */ }
            }, ct));
        }
        await Task.WhenAll(collectTasks).ConfigureAwait(false);

        // TLS probing.
        var probeJobs = new List<(string Domain, string Ip, List<string> Sources)>();
        foreach (var domain in CoreDomains)
        {
            var list = cands[domain]
                .OrderBy(c => c.Sources.Min(SourcePriority)).ThenBy(c => c.Ip, StringComparer.Ordinal).Take(20).ToList();
            foreach (var c in list) probeJobs.Add((domain, c.Ip, c.Sources.ToList()));
        }
        using var probeSem = new SemaphoreSlim(24);
        var probes = new List<Probe>();
        var probeGate = new object();
        await Task.WhenAll(probeJobs.Select(async job =>
        {
            await probeSem.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var (ok, ms, err) = await TlsProbeAsync(job.Domain, job.Ip, ct).ConfigureAwait(false);
                lock (probeGate) probes.Add(new Probe(job.Domain, job.Ip, job.Sources, ok, ms, err));
            }
            finally { probeSem.Release(); }
        })).ConfigureAwait(false);

        var verified = CoreDomains.ToDictionary(d => d, d => probes.Where(p => p.Domain == d && p.Ok).OrderBy(p => p.Ms).ToList());
        var attempts = CoreDomains.ToDictionary(d => d, d => probes.Count(p => p.Domain == d));
        var lastErr = new Dictionary<string, string>();
        foreach (var p in probes.Where(p => !p.Ok)) lastErr[p.Domain] = p.Err;

        // HTTPS application validation.
        var valJobs = new List<(string Domain, string Ip)>();
        foreach (var domain in CoreDomains)
        {
            var limit = Seeds.ContainsKey(domain) ? 16 : 10;
            foreach (var p in verified[domain].Take(limit)) valJobs.Add((domain, p.Ip));
        }
        var valResults = new Dictionary<string, (bool ok, string err)>();
        using var valSem = new SemaphoreSlim(16);
        var valGate = new object();
        await Task.WhenAll(valJobs.Select(async job =>
        {
            await valSem.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var res = await HttpsValidateAsync(job.Domain, job.Ip, ct).ConfigureAwait(false);
                lock (valGate) valResults[$"{job.Domain}|{job.Ip}"] = res;
            }
            finally { valSem.Release(); }
        })).ConfigureAwait(false);

        var domains = new List<DomainResult>();
        foreach (var domain in CoreDomains)
        {
            var list = verified[domain];
            var att = attempts[domain];
            if (list.Count == 0)
            {
                domains.Add(new DomainResult
                {
                    Domain = domain, Attempts = att,
                    Error = att == 0 ? "未获取到候选 IP" : $"{att} 个候选 IP 均不可用（{(lastErr.TryGetValue(domain, out var le) ? le : "连接失败")}）",
                });
                continue;
            }
            var valid = list.Where(p => valResults.TryGetValue($"{domain}|{p.Ip}", out var r) && r.ok).ToList();
            var primary = valid.FirstOrDefault() ?? list[0];
            var fallbacks = new List<string>();
            var seen = new HashSet<string> { primary.Ip };
            void AddFallback(string ip) { if (fallbacks.Count < 8 && ip.Length > 0 && seen.Add(ip)) fallbacks.Add(ip); }
            foreach (var p in valid) AddFallback(p.Ip);
            foreach (var p in list) AddFallback(p.Ip);
            foreach (var c in cands[domain]) AddFallback(c.Ip);
            domains.Add(new DomainResult
            {
                Domain = domain, Ip = primary.Ip, FallbackIps = fallbacks, LatencyMs = Math.Max(1, primary.Ms),
                Source = string.Join("+", primary.Sources), Ok = true, TlsOnly = valid.Count == 0, Attempts = att,
            });
        }
        return new ScanResult { At = TimeUtil.NowMs(), DurationMs = started.ElapsedMilliseconds, Domains = domains };
    }
}
