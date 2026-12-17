using System.Net;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace GitHubGreen.Core.Tests;

public sealed class ProxyAndDownloadTests
{
    private static async Task<string> ReadHeadersAsync(NetworkStream stream)
    {
        var data = new List<byte>();
        var one = new byte[1];
        while (data.Count < 32768)
        {
            var n = await stream.ReadAsync(one, 0, 1);
            if (n <= 0) break;
            data.Add(one[0]);
            int c = data.Count;
            if (c >= 4 && data[c - 4] == '\r' && data[c - 3] == '\n' && data[c - 2] == '\r' && data[c - 1] == '\n')
                return Encoding.ASCII.GetString(data.ToArray());
        }
        return Encoding.ASCII.GetString(data.ToArray());
    }

    [Fact]
    public async Task ProxyServer_TunnelsConnectAndServesPac()
    {
        using var echoCts = new CancellationTokenSource();
        var echo = new TcpListener(IPAddress.Loopback, 52631);
        echo.Start();
        var echoPort = ((IPEndPoint)echo.LocalEndpoint).Port;
        var acceptTask = Task.Run(async () =>
        {
            while (!echoCts.IsCancellationRequested)
            {
                TcpClient conn;
                try { conn = await TestCompat.AcceptAsync(echo, echoCts.Token); }
                catch { break; }
                _ = Task.Run(async () =>
                {
                    using (conn)
                    {
                        var s = conn.GetStream();
                        var buf = new byte[1024];
                        while (true)
                        {
                            int n;
                            try { n = await s.ReadAsync(buf, 0, buf.Length, echoCts.Token); } catch { break; }
                            if (n <= 0) break;
                            try { await s.WriteAsync(buf, 0, n, echoCts.Token); } catch { break; }
                        }
                    }
                });
            }
        });

        try
        {
            var port = FreePort.Pick();
            using var proxy = new ProxyServer();
            Assert.Throws<ArgumentException>(() => proxy.Start(80, new Dictionary<string, List<string>>()));
            proxy.Start(port, new Dictionary<string, List<string>> { ["example.test"] = new() { "127.0.0.1" } });
            var snap = proxy.Snapshot();
            Assert.True(snap.Running);
            Assert.Equal($"127.0.0.1:{port}", snap.Addr);

            // CONNECT tunnel to the local echo server.
            using (var client = new TcpClient())
            {
                await client.ConnectAsync(IPAddress.Loopback, port);
                var stream = client.GetStream();
                var req = Encoding.ASCII.GetBytes($"CONNECT example.test:{echoPort} HTTP/1.1\r\nHost: example.test:{echoPort}\r\n\r\n");
                await stream.WriteAsync(req, 0, req.Length);
                var headers = await ReadHeadersAsync(stream);
                Assert.Contains("200 Connection Established", headers);
                var hello = Encoding.ASCII.GetBytes("hello-green");
                await stream.WriteAsync(hello, 0, hello.Length);
                var read = new byte[11];
                int got = 0;
                while (got < read.Length)
                {
                    var n = await stream.ReadAsync(read, got, read.Length - got);
                    if (n <= 0) break;
                    got += n;
                }
                Assert.Equal("hello-green", Encoding.ASCII.GetString(read, 0, got));
            }

            // PAC endpoint.
            using (var client = new TcpClient())
            {
                await client.ConnectAsync(IPAddress.Loopback, port);
                var stream = client.GetStream();
                var req = Encoding.ASCII.GetBytes("GET /pac HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(req, 0, req.Length);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var body = await reader.ReadToEndAsync();
                Assert.Contains("200 OK", body);
                Assert.Contains("FindProxyForURL", body);
                Assert.Contains($"PROXY 127.0.0.1:{port}; DIRECT", body);
            }

            await Task.Delay(150);
            var after = proxy.Snapshot();
            Assert.True(after.Total >= 2);
            Assert.True(after.BytesUp >= 11);
            Assert.True(after.BytesDown >= 11);
            Assert.Equal($"http://127.0.0.1:{port}/pac", after.PacUrl);

            proxy.Stop();
            Assert.False(proxy.Snapshot().Running);
        }
        finally
        {
            echoCts.Cancel();
            try { echo.Stop(); } catch { }
            try { await TestCompat.WaitWithTimeoutAsync(acceptTask, 2000); } catch { }
        }
    }

    [Fact]
    public void ProxyServer_RejectsInvalidPort()
    {
        using var proxy = new ProxyServer();
        Assert.Throws<ArgumentException>(() => proxy.Start(70000, new Dictionary<string, List<string>>()));
        Assert.False(proxy.Snapshot().Running);
    }

    [Fact]
    public async Task DownloadManager_DownloadsDeduplicatesRetriesAndCancels()
    {
        using var server = new MiniHttpServer();
        using var tmp = new TempDir();
        var manager = new DownloadManager(tmp.Path, () => new List<Mirror>(), () => { });

        var payload = Enumerable.Range(0, 5000).Select(i => (byte)(i % 251)).ToArray();
        server.AddFile("/file.bin", payload);
        var task = manager.Start(server.BaseUrl + "/file.bin", "auto");
        var done = await WaitStatusAsync(manager, task.Id, "done", 6000);
        Assert.NotNull(done);
        Assert.Equal(payload, File.ReadAllBytes(done!.Path));
        Assert.Equal("file.bin", done.Filename);

        var second = manager.Start(server.BaseUrl + "/file.bin", "auto");
        var done2 = await WaitStatusAsync(manager, second.Id, "done", 6000);
        Assert.NotNull(done2);
        Assert.Equal("file (1).bin", done2!.Filename);
        Assert.Equal(payload, File.ReadAllBytes(done2.Path));

        // Failed download can be retried once the server recovers.
        server.AddMissing("/retry.bin");
        var retryTask = manager.Start(server.BaseUrl + "/retry.bin", "auto");
        var failed = await WaitStatusAsync(manager, retryTask.Id, "failed", 6000);
        Assert.NotNull(failed);
        Assert.Contains("失败", failed!.Error);
        Assert.False(File.Exists(failed.Path));
        server.AddFile("/retry.bin", new byte[] { 1, 2, 3, 4 });
        manager.Retry(retryTask.Id);
        var retried = await WaitStatusAsync(manager, retryTask.Id, "done", 6000);
        Assert.NotNull(retried);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(retried!.Path));

        // Cancel an in-flight download and ensure the .part file is cleaned up.
        server.AddSlow("/slow.bin", 400_000, 4096, 15);
        var slow = manager.Start(server.BaseUrl + "/slow.bin", "auto");
        var deadline = DateTime.UtcNow.AddSeconds(6);
        while (DateTime.UtcNow < deadline)
        {
            var cur = manager.Snapshot().First(t => t.Id == slow.Id);
            if (cur.Status == "downloading" && cur.Done > 0) break;
            await Task.Delay(30);
        }
        manager.Cancel(slow.Id);
        var canceled = await WaitStatusAsync(manager, slow.Id, "canceled", 6000);
        Assert.NotNull(canceled);
        Assert.False(File.Exists(canceled!.Path + ".part"));
        Assert.False(File.Exists(canceled.Path));

        manager.Remove(retryTask.Id);
        Assert.DoesNotContain(manager.Snapshot(), t => t.Id == retryTask.Id);
        await Assert.ThrowsAsync<ArgumentException>(() => Task.Run(() => manager.Start("not a url", "auto")));
    }

    private static async Task<DownloadTask?> WaitStatusAsync(DownloadManager manager, string id, string status, int timeoutMs)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            var task = manager.Snapshot().FirstOrDefault(t => t.Id == id);
            if (task != null && task.Status == status) return task;
            if (task != null && status != "downloading" && task.Status is "done" or "failed" or "canceled") return task.Status == status ? task : null;
            await Task.Delay(40);
        }
        return null;
    }
}
