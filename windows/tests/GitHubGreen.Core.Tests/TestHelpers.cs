using System.Net;
using System.Net.Sockets;
using System.Text;

namespace GitHubGreen.Core.Tests;

internal sealed class TempDir : IDisposable
{
    public string Path { get; }

    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "githubgreen-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try { Directory.Delete(Path, true); } catch { }
    }
}

internal static class TestCompat
{
    public static Task WriteAsync(Stream stream, byte[] data, CancellationToken ct = default)
        => stream.WriteAsync(data, 0, data.Length, ct);

    public static async Task<TcpClient> AcceptAsync(TcpListener listener, CancellationToken ct)
    {
#if NETFRAMEWORK
        var task = listener.AcceptTcpClientAsync();
        var cancel = Task.Delay(Timeout.Infinite, ct);
        if (await Task.WhenAny(task, cancel) != task)
        {
            _ = task.ContinueWith(t => { try { _ = t.Exception; } catch { } }, TaskScheduler.Default);
            throw new OperationCanceledException("操作已取消", ct);
        }
        return await task;
#else
        return await listener.AcceptTcpClientAsync(ct);
#endif
    }

    public static async Task WaitWithTimeoutAsync(Task task, int timeoutMs)
    {
        var done = await Task.WhenAny(task, Task.Delay(timeoutMs));
        if (done != task) throw new TimeoutException("等待超时");
        await task;
    }
}

internal static class FreePort
{
    public static int Pick()
    {
        for (int i = 0; i < 20; i++)
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            try
            {
                l.Start();
                var port = ((IPEndPoint)l.LocalEndpoint).Port;
                if (port >= 1024) return port;
            }
            finally { try { l.Stop(); } catch { } }
        }
        return 17890;
    }
}

/// <summary>Tiny HTTP/1.1 file server for downloader and updater tests (GET only).</summary>
internal sealed class MiniHttpServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly Dictionary<string, Func<NetworkStream, Task>> _routes = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;

    public int Port { get; }
    public string BaseUrl => $"http://127.0.0.1:{Port}";

    public MiniHttpServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _loop = Task.Run(AcceptLoopAsync);
    }

    public void AddFile(string path, byte[] content)
    {
        _routes[path] = async stream =>
        {
            var head = $"HTTP/1.1 200 OK\r\nContent-Length: {content.Length}\r\nContent-Type: application/octet-stream\r\nConnection: close\r\n\r\n";
            await TestCompat.WriteAsync(stream, Encoding.ASCII.GetBytes(head));
            await TestCompat.WriteAsync(stream, content);
            await stream.FlushAsync();
        };
    }

    public void AddText(string path, string content) => AddFile(path, Encoding.UTF8.GetBytes(content));

    public void AddMissing(string path)
    {
        _routes[path] = async stream =>
        {
            var head = "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            await TestCompat.WriteAsync(stream, Encoding.ASCII.GetBytes(head));
            await stream.FlushAsync();
        };
    }

    public void AddSlow(string path, int totalBytes, int chunkBytes, int delayMs)
    {
        _routes[path] = async stream =>
        {
            var head = $"HTTP/1.1 200 OK\r\nContent-Length: {totalBytes}\r\nConnection: close\r\n\r\n";
            await TestCompat.WriteAsync(stream, Encoding.ASCII.GetBytes(head));
            var chunk = new byte[Math.Min(chunkBytes, totalBytes)];
            for (int i = 0; i < chunk.Length; i++) chunk[i] = (byte)'x';
            int sent = 0;
            while (sent < totalBytes)
            {
                var n = Math.Min(chunk.Length, totalBytes - sent);
                try
                {
                    await stream.WriteAsync(chunk, 0, n, _cts.Token);
                    await stream.FlushAsync(_cts.Token);
                }
                catch { return; }
                sent += n;
                await Task.Delay(delayMs, _cts.Token);
            }
        };
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await TestCompat.AcceptAsync(_listener, _cts.Token); }
            catch { break; }
            _ = Task.Run(async () =>
            {
                using (client)
                {
                    try
                    {
                        var stream = client.GetStream();
                        var header = await ReadHeadersAsync(stream);
                        if (header == null) return;
                        var line = header.Substring(0, header.IndexOf("\r\n", StringComparison.Ordinal));
                        var parts = line.Split(' ');
                        var path = parts.Length >= 2 ? parts[1] : "/";
                        if (_routes.TryGetValue(path, out var handler)) await handler(stream);
                        else
                        {
                            var head = "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                            await TestCompat.WriteAsync(stream, Encoding.ASCII.GetBytes(head));
                        }
                    }
                    catch { }
                }
            });
        }
    }

    private static async Task<string?> ReadHeadersAsync(NetworkStream stream)
    {
        var data = new List<byte>();
        var one = new byte[1];
        while (data.Count < 32768)
        {
            int n;
            try { n = await stream.ReadAsync(one, 0, 1); } catch { return null; }
            if (n <= 0) return null;
            data.Add(one[0]);
            int c = data.Count;
            if (c >= 4 && data[c - 4] == '\r' && data[c - 3] == '\n' && data[c - 2] == '\r' && data[c - 1] == '\n')
                return Encoding.ASCII.GetString(data.ToArray());
        }
        return null;
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        try { _loop.Wait(1000); } catch { }
        _cts.Dispose();
    }
}
