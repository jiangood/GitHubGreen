using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace GitHubGreen.Core.Tests;

public sealed class UpdateAndAppCoreTests
{
    private static byte[] MakeZip(string entryName, byte[] content)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            var entry = zip.CreateEntry(entryName);
            using var s = entry.Open();
            s.Write(content, 0, content.Length);
        }
        return ms.ToArray();
    }

    private static string Sha256(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
    }

    [Fact]
    public async Task UpdateService_AppliesVerifiedZipAndReplacesExecutable()
    {
        using var server = new MiniHttpServer();
        using var tmp = new TempDir();
        var dataDir = tmp.File("data");
        Directory.CreateDirectory(dataDir);
        var exePath = tmp.File("GitHubGreen.exe");
        File.WriteAllText(exePath, "old-binary");

        const string assetName = "GitHubGreen-9.9.9-windows-amd64.zip";
        var zip = MakeZip("GitHubGreen.exe", Encoding.UTF8.GetBytes("new-binary"));
        server.AddFile("/" + assetName, zip);
        server.AddText("/SHA256SUMS.txt", $"{Sha256(zip)}  {assetName}\n");

        var state = new UpdateInfo
        {
            CurrentVersion = AppInfo.Version,
            LatestVersion = "9.9.9",
            HasUpdate = true,
            AssetName = assetName,
            AssetUrl = server.BaseUrl + "/" + assetName,
            ChecksumsUrl = server.BaseUrl + "/SHA256SUMS.txt",
            State = "available",
        };
        var service = new UpdateService(() => exePath, () => dataDir, () => null, mutate => mutate(state), () => state);
        await service.ApplyAsync();

        Assert.Equal("new-binary", File.ReadAllText(exePath));
        Assert.Equal("installed", state.State);
        Assert.True(state.CanRestart);
        Assert.True(state.HasUpdate); // still says latest until restart; UI shows installed state
        Assert.Equal("", state.Error);
        Assert.NotEmpty(Directory.GetFiles(tmp.Path, "GitHubGreen.exe.old-*"));
        Assert.False(File.Exists(Path.Combine(dataDir, "updates", assetName)));

        UpdateService.CleanupOldExecutables(exePath);
        Assert.Empty(Directory.GetFiles(tmp.Path, "GitHubGreen.exe.old-*"));
        Assert.Empty(Directory.GetFiles(tmp.Path, ".GitHubGreen.update-*"));
    }

    [Fact]
    public async Task UpdateService_ChecksumMismatch_AbortsWithoutTouchingExecutable()
    {
        using var server = new MiniHttpServer();
        using var tmp = new TempDir();
        var dataDir = tmp.File("data");
        Directory.CreateDirectory(dataDir);
        var exePath = tmp.File("GitHubGreen.exe");
        File.WriteAllText(exePath, "old-binary");

        const string assetName = "GitHubGreen-9.9.9-windows-amd64.zip";
        var zip = MakeZip("GitHubGreen.exe", Encoding.UTF8.GetBytes("new-binary"));
        server.AddFile("/" + assetName, zip);
        server.AddText("/SHA256SUMS.txt", $"{new string('0', 64)}  {assetName}\n");

        var state = new UpdateInfo
        {
            CurrentVersion = AppInfo.Version,
            LatestVersion = "9.9.9",
            HasUpdate = true,
            AssetName = assetName,
            AssetUrl = server.BaseUrl + "/" + assetName,
            ChecksumsUrl = server.BaseUrl + "/SHA256SUMS.txt",
            State = "available",
        };
        var service = new UpdateService(() => exePath, () => dataDir, () => null, mutate => mutate(state), () => state);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplyAsync());
        Assert.Contains("SHA-256", ex.Message);
        Assert.Equal("old-binary", File.ReadAllText(exePath));
        Assert.Equal("error", state.State);
        Assert.False(state.CanRestart);
        Assert.Empty(Directory.GetFiles(tmp.Path, "GitHubGreen.exe.old-*"));
    }

    [Fact]
    public async Task UpdateService_RequiresAvailableUpdate()
    {
        using var tmp = new TempDir();
        var state = new UpdateInfo { State = "idle", HasUpdate = false };
        var service = new UpdateService(() => tmp.File("x.exe"), () => tmp.Path, () => null, mutate => mutate(state), () => state);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplyAsync());
        Assert.Contains("检查更新", ex.Message);
        Assert.Equal("error", state.State);
    }

    [Fact]
    public async Task AppCore_StateSettingsPersistenceAndProxyLifecycle()
    {
        using var tmp = new TempDir();
        var hostsPath = tmp.File("hosts");
        File.WriteAllText(hostsPath, "127.0.0.1 localhost\n");
        var oldHostsEnv = Environment.GetEnvironmentVariable("GITHUBGREEN_HOSTS_FILE");
        Environment.SetEnvironmentVariable("GITHUBGREEN_HOSTS_FILE", hostsPath);
        var dataDir = tmp.File("data");
        var exePath = tmp.File("GitHubGreen.exe");
        try
        {
            using (var core = new AppCore(exePath: exePath, dataDirOverride: dataDir))
            {
                var st = core.State;
                Assert.Equal(AppInfo.Version, st.Version);
                Assert.Equal("windows", st.Platform.OS);
                Assert.Equal("amd64", st.Platform.Arch);
                Assert.Equal(dataDir, st.Platform.DataDir);
                Assert.Equal(hostsPath, st.Hosts.Path);
                Assert.Equal(5, st.Mirrors.Count);
                Assert.False(st.Proxy.Running);
                Assert.False(st.Hosts.Applied);
                Assert.Empty(st.Downloads);

                Assert.Equal(MirrorLogic.Builtins.Length + 1, core.Convert("github.com/o/r/archive.zip").Candidates.Count);

                var port = FreePort.Pick();
                var (settings, warning) = await core.UpdateSettingsAsync(port, true, new List<string> { "https://my.mirror.example.com" });
                Assert.Equal(port, settings.ProxyPort);
                Assert.True(settings.AutoAccelerate);
                Assert.Single(settings.CustomMirrors);
                Assert.Equal("", warning);

                var updated = core.State;
                Assert.Equal(MirrorLogic.Builtins.Length + 1, updated.Mirrors.Count);
                Assert.Equal("https://my.mirror.example.com/{url}", updated.Settings.CustomMirrors[0]);

                core.ProxyStart();
                Assert.True(core.Proxy.Running);
                Assert.Equal($"127.0.0.1:{port}", core.State.Proxy.Addr);
                core.ProxyStop();
                Assert.False(core.Proxy.Running);

                await Assert.ThrowsAsync<InvalidOperationException>(() => core.UpdateSettingsAsync(80, false, new List<string>()));
                await Assert.ThrowsAsync<InvalidOperationException>(() => core.UpdateSettingsAsync(port, false, new List<string> { "bad://mirror" }));
                Assert.Throws<ArgumentException>(() => core.StartDownload("not a url", "auto"));
                Assert.Throws<ArgumentException>(() => core.StartDownload("https://user:secret@github.com/o/r/archive.zip", "auto"));
            }

            // State is persisted and reloaded in a fresh instance.
            using (var reloaded = new AppCore(exePath: exePath, dataDirOverride: dataDir))
            {
                var st = reloaded.State;
                Assert.True(st.Settings.AutoAccelerate);
                Assert.Single(st.Settings.CustomMirrors);
                Assert.Equal("https://my.mirror.example.com/{url}", st.Settings.CustomMirrors[0]);
                Assert.Equal(MirrorLogic.Builtins.Length + 1, st.Mirrors.Count);
                reloaded.CleanupOnShutdown();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("GITHUBGREEN_HOSTS_FILE", oldHostsEnv);
        }
    }
}
