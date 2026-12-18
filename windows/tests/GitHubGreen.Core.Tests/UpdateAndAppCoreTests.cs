using Xunit;

namespace GitHubGreen.Core.Tests;

public sealed class UpdateAndAppCoreTests
{
    [Fact]
    public async Task UpdateService_DownloadsZipToDataDirectory()
    {
        using var server = new MiniHttpServer();
        using var tmp = new TempDir();
        const string assetName = "GitHubGreen-9.9.9-windows-amd64.zip";
        var payload = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        server.AddFile("/" + assetName, payload);
        var state = new UpdateInfo
        {
            CurrentVersion = AppInfo.Version,
            LatestVersion = "9.9.9",
            HasUpdate = true,
            AssetName = assetName,
            AssetUrl = server.BaseUrl + "/" + assetName,
            State = "available",
        };
        var service = new UpdateService(() => tmp.Path, mutate => mutate(state));
        long lastDone = 0, lastTotal = 0;
        var path = await service.DownloadAsync(state, (done, total) => { lastDone = done; lastTotal = total; });

        Assert.Equal(tmp.File(assetName), path);
        Assert.Equal(payload, File.ReadAllBytes(path));
        Assert.Equal(path, state.DownloadedPath);
        Assert.Equal(payload.Length, lastDone);
        Assert.Equal(payload.Length, lastTotal);
        Assert.False(File.Exists(path + ".part"));

        var exe = new UpdateInfo
        {
            CurrentVersion = AppInfo.Version,
            LatestVersion = "9.9.9",
            HasUpdate = true,
            AssetName = "GitHubGreen-9.9.9.exe",
            AssetUrl = "https://example.com/GitHubGreen-9.9.9.exe",
            State = "available",
        };
        var exeFailed = await Assert.ThrowsAsync<InvalidOperationException>(() => service.DownloadAsync(exe));
        Assert.Contains("zip", exeFailed.Message);

        var missing = new UpdateInfo { HasUpdate = false };
        var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => service.DownloadAsync(missing));
        Assert.Contains("检查更新", failed.Message);
    }

    [Fact]
    public async Task AppCore_AutoRefresh_SkipsWhenHostsNotAccelerated()
    {
        Assert.Equal(30, AppCore.AutoRefreshIntervalMinutes);
        using var tmp = new TempDir();
        var hostsPath = tmp.File("hosts");
        File.WriteAllText(hostsPath, "127.0.0.1 localhost\n");
        var oldHostsEnv = Environment.GetEnvironmentVariable("GITHUBGREEN_HOSTS_FILE");
        Environment.SetEnvironmentVariable("GITHUBGREEN_HOSTS_FILE", hostsPath);
        try
        {
            var core = new AppCore(exePath: tmp.File("GitHubGreen.exe"), dataDirOverride: tmp.File("data"));
            Assert.False(await core.AutoRefreshHostsAsync());
            Assert.Equal("127.0.0.1 localhost\n", File.ReadAllText(hostsPath));
            core.CleanupOnShutdown();
        }
        finally
        {
            Environment.SetEnvironmentVariable("GITHUBGREEN_HOSTS_FILE", oldHostsEnv);
        }
    }

    [Fact]
    public void AppCore_AutoStart_DefaultsOffAndPersists()
    {
        using var tmp = new TempDir();
        var hostsPath = tmp.File("hosts");
        File.WriteAllText(hostsPath, "127.0.0.1 localhost\n");
        var oldHostsEnv = Environment.GetEnvironmentVariable("GITHUBGREEN_HOSTS_FILE");
        Environment.SetEnvironmentVariable("GITHUBGREEN_HOSTS_FILE", hostsPath);
        try
        {
            var dataDir = tmp.File("data");
            var exePath = tmp.File("GitHubGreen.exe");
            var core = new AppCore(exePath: exePath, dataDirOverride: dataDir);
            try
            {
                Assert.False(core.AutoStart);
                Assert.False(core.State.AutoStart);
                core.SetAutoStart(true);
                Assert.True(core.AutoStart);
                Assert.True(core.State.AutoStart);
            }
            finally { core.CleanupOnShutdown(); }

            var reloaded = new AppCore(exePath: exePath, dataDirOverride: dataDir);
            try
            {
                Assert.True(reloaded.AutoStart);
                reloaded.SetAutoStart(false);
                Assert.False(reloaded.AutoStart);
                Assert.False(reloaded.State.AutoStart);
            }
            finally { reloaded.CleanupOnShutdown(); }

            var finalCore = new AppCore(exePath: exePath, dataDirOverride: dataDir);
            try { Assert.False(finalCore.AutoStart); }
            finally { finalCore.CleanupOnShutdown(); }
        }
        finally
        {
            Environment.SetEnvironmentVariable("GITHUBGREEN_HOSTS_FILE", oldHostsEnv);
        }
    }

    [Fact]
    public async Task AppCore_StateAndHostsLifecycle()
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
            var core = new AppCore(exePath: exePath, dataDirOverride: dataDir);
            {
                var st = core.State;
                Assert.Equal(AppInfo.Version, st.Version);
                Assert.Equal("windows", st.Platform.OS);
                Assert.Equal("amd64", st.Platform.Arch);
                Assert.Equal(dataDir, st.Platform.DataDir);
                Assert.Equal(hostsPath, st.Hosts.Path);
                Assert.False(st.Hosts.Applied);
                Assert.Null(st.Scan);
                Assert.Equal("idle", st.Update.State);

                core.SaveState();
                core.CleanupOnShutdown();
            }

            var reloaded = new AppCore(exePath: exePath, dataDirOverride: dataDir);
            {
                var st = reloaded.State;
                Assert.False(st.Hosts.Applied);
                Assert.Null(st.Scan);
                reloaded.CleanupOnShutdown();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("GITHUBGREEN_HOSTS_FILE", oldHostsEnv);
        }
        await Task.CompletedTask;
    }
}
