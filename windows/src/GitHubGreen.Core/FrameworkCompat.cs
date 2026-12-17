using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;

namespace GitHubGreen.Core;

/// <summary>Small net48 / net8 compatibility layer for runtime APIs used by the client.</summary>
internal static class Compat
{
    public static string ExecutablePath()
    {
#if NETFRAMEWORK
        try
        {
            using var p = Process.GetCurrentProcess();
            var path = p.MainModule?.FileName;
            if (!string.IsNullOrEmpty(path)) return path!;
        }
        catch { }
        return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GitHubGreen.exe");
#else
        try
        {
            if (!string.IsNullOrEmpty(Environment.ProcessPath)) return Environment.ProcessPath!;
        }
        catch { }
        return Path.Combine(AppContext.BaseDirectory, "GitHubGreen.exe");
#endif
    }

    public static long TickMs() => (long)(Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);

    public static void MoveReplace(string source, string destination)
    {
#if NETFRAMEWORK
        if (File.Exists(destination)) File.Delete(destination);
        File.Move(source, destination);
#else
        File.Move(source, destination, true);
#endif
    }

    public static string HexLower(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();

    public static async Task<string> Sha256FileHexAsync(string path, CancellationToken ct)
    {
        using var sha = SHA256.Create();
        using var fs = File.OpenRead(path);
        var hash = await Task.Run(() => sha.ComputeHash(fs), ct).ConfigureAwait(false);
        return HexLower(hash);
    }

    public static string JoinArguments(IEnumerable<string> args)
    {
        var list = new List<string>();
        foreach (var arg in args) list.Add(QuoteArgument(arg ?? ""));
        return string.Join(" ", list);
    }

    private static string QuoteArgument(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0) return arg;
        var sb = new StringBuilder("\"");
        int backslashes = 0;
        foreach (var ch in arg)
        {
            if (ch == '\\') { backslashes++; continue; }
            if (ch == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
            }
            else
            {
                sb.Append('\\', backslashes);
                sb.Append(ch);
            }
            backslashes = 0;
        }
        sb.Append('\\', backslashes * 2);
        sb.Append('"');
        return sb.ToString();
    }

    public static async Task ConnectAsync(TcpClient client, string host, int port, CancellationToken ct)
    {
#if NETFRAMEWORK
        var task = IPAddress.TryParse(host, out var ip)
            ? client.ConnectAsync(ip, port)
            : client.ConnectAsync(host, port);
        await WaitWithCancellationAsync(task, ct).ConfigureAwait(false);
#else
        await client.ConnectAsync(host, port, ct).ConfigureAwait(false);
#endif
    }

    public static async Task<TcpClient> AcceptTcpClientAsync(TcpListener listener, CancellationToken ct)
    {
#if NETFRAMEWORK
        var task = listener.AcceptTcpClientAsync();
        return await WaitWithCancellationAsync(task, ct).ConfigureAwait(false);
#else
        return await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
#endif
    }

    public static async Task AuthenticateTlsAsync(SslStream ssl, string host, bool checkRevocation, CancellationToken ct)
    {
#if NETFRAMEWORK
        var task = ssl.AuthenticateAsClientAsync(host, null, SslProtocols.Tls12, checkRevocation);
        await WaitWithCancellationAsync(task, ct).ConfigureAwait(false);
#else
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = host,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateRevocationCheckMode = checkRevocation
                ? System.Security.Cryptography.X509Certificates.X509RevocationMode.Online
                : System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck,
        }, ct).ConfigureAwait(false);
#endif
    }

    public static async Task WaitWithCancellationAsync(Task task, CancellationToken ct)
    {
        if (!ct.CanBeCanceled)
        {
            await task.ConfigureAwait(false);
            return;
        }
        var cancel = new TaskCompletionSource<bool>();
        using (ct.Register(() => { try { cancel.TrySetResult(true); } catch { } }))
        {
            var first = await Task.WhenAny(task, cancel.Task).ConfigureAwait(false);
            if (first != task)
            {
                ObserveFault(task);
                throw new OperationCanceledException("操作已取消", ct);
            }
        }
        await task.ConfigureAwait(false);
    }

    public static async Task<T> WaitWithCancellationAsync<T>(Task<T> task, CancellationToken ct)
    {
        if (!ct.CanBeCanceled) return await task.ConfigureAwait(false);
        var cancel = new TaskCompletionSource<bool>();
        using (ct.Register(() => { try { cancel.TrySetResult(true); } catch { } }))
        {
            var first = await Task.WhenAny(task, cancel.Task).ConfigureAwait(false);
            if (first != task)
            {
                ObserveFault(task);
                throw new OperationCanceledException("操作已取消", ct);
            }
        }
        return await task.ConfigureAwait(false);
    }

    private static void ObserveFault(Task task)
    {
        _ = task.ContinueWith(t =>
        {
            try { _ = t.Exception; } catch { }
        }, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
