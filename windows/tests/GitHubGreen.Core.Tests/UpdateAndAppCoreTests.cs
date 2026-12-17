using Xunit;

namespace GitHubGreen.Core.Tests;

public sealed class UpdateAndAppCoreTests
{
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
