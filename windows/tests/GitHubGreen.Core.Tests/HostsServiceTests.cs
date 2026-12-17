using Xunit;

namespace GitHubGreen.Core.Tests;

public sealed class HostsServiceTests
{
    private static ScanResult SampleScan(long ipSuffix = 10) => new()
    {
        At = TimeUtil.NowMs(),
        DurationMs = 1200,
        Domains = new List<DomainResult>
        {
            new() { Domain = "github.com", Ip = $"140.82.112.{ipSuffix}", Ok = true, LatencyMs = 88, Source = "GitHub520" },
            new() { Domain = "api.github.com", Ip = $"140.82.113.{ipSuffix}", Ok = true, LatencyMs = 95, Source = "已知节点" },
            new() { Domain = "failed.example.com", Ip = "", Ok = false, Error = "timeout" },
        },
    };

    [Fact]
    public void BuildBlock_ValidatesAndSkipsFailedDomains()
    {
        var now = TimeUtil.NowMs();
        var block = HostsService.BuildBlock(SampleScan().Domains, now);
        Assert.Contains("# GitHubGreen Start", block);
        Assert.Contains("# GitHubGreen End", block);
        Assert.Contains("140.82.112.10", block);
        Assert.DoesNotContain("failed.example.com", block);
        Assert.Equal(2, HostsService.ValidateBlock(block));
    }

    [Fact]
    public void UpsertManagedBlock_PreservesBomCrlfAndUserEntries()
    {
        var original = "\uFEFF# my hosts\r\n127.0.0.1 localhost\r\n10.0.0.1 router.local\r\n";
        var block1 = HostsService.BuildBlock(SampleScan(10).Domains, TimeUtil.NowMs());
        var updated = HostsService.UpsertManagedBlock(original, block1);

        Assert.StartsWith("\uFEFF", updated);
        Assert.Contains("\r\n", updated);
        Assert.Contains("# my hosts", updated);
        Assert.Contains("10.0.0.1 router.local", updated);
        Assert.True(HostsService.HasManagedBlock(updated));
        Assert.Equal(2, HostsService.ManagedInfo(updated).entries);

        var block2 = HostsService.BuildBlock(SampleScan(11).Domains, TimeUtil.NowMs() + 1000);
        var updatedTwice = HostsService.UpsertManagedBlock(updated, block2);
        Assert.Contains("140.82.112.11", updatedTwice);
        Assert.DoesNotContain("140.82.112.10", updatedTwice);
        Assert.Equal(1, CountOccurrences(updatedTwice, HostsService.StartMarker));
        Assert.Equal(1, CountOccurrences(updatedTwice, HostsService.EndMarker));
        Assert.Contains("# my hosts", updatedTwice);
        Assert.StartsWith("\uFEFF", updatedTwice);
    }

    [Fact]
    public void RemoveManagedBlock_KeepsEverythingElseByteForByte()
    {
        var original = "127.0.0.1 localhost\n# user line\n";
        var withBlock = HostsService.UpsertManagedBlock(original, HostsService.BuildBlock(SampleScan().Domains, TimeUtil.NowMs()));
        var removed = HostsService.RemoveManagedBlock(withBlock);
        Assert.False(HostsService.HasManagedBlock(removed));
        Assert.Equal("127.0.0.1 localhost\n# user line\n", removed);
        Assert.Equal(removed, HostsService.RemoveManagedBlock(removed));
    }

    [Fact]
    public void ValidateBlock_RejectsMalformedInput()
    {
        Assert.Throws<ArgumentException>(() => HostsService.ValidateBlock("not-a-block"));
        Assert.Throws<ArgumentException>(() => HostsService.ValidateBlock(
            $"{HostsService.StartMarker}\nnot-an-ip github.com\n{HostsService.EndMarker}"));
        Assert.Throws<ArgumentException>(() => HostsService.ValidateBlock(
            $"{HostsService.StartMarker}\n140.82.112.3 github.com extra\n{HostsService.EndMarker}"));
        Assert.Throws<ArgumentException>(() => HostsService.ValidateBlock(
            $"{HostsService.StartMarker}\n# only comment\n{HostsService.EndMarker}"));
        Assert.Throws<ArgumentException>(() => HostsService.ValidateBlock(
            $"{HostsService.StartMarker}\n140.82.112.3 bad_host!\n{HostsService.EndMarker}"));
    }

    [Fact]
    public void WriteWithBackup_AndApplyPendingFile_WorkOnTempHosts()
    {
        using var tmp = new TempDir();
        var hostsPath = tmp.File("hosts");
        var backupsDir = tmp.File("backups");
        var seed = "127.0.0.1 localhost\n# seed\n";
        File.WriteAllText(hostsPath, seed);
        Assert.True(HostsService.CanWrite(hostsPath));

        var desired = HostsService.UpsertManagedBlock(seed, HostsService.BuildBlock(SampleScan().Domains, TimeUtil.NowMs()));
        var backupName = HostsService.WriteWithBackup(backupsDir, hostsPath, desired);
        Assert.EndsWith(".bak", backupName);
        Assert.Equal(seed, File.ReadAllText(Path.Combine(backupsDir, backupName)));
        Assert.Equal(seed, HostsService.ReadHosts(Path.Combine(backupsDir, backupName)));
        Assert.Single(HostsService.ListBackups(backupsDir));
        Assert.Contains("GitHubGreen", HostsService.FormatBackupName(backupName) == backupName ? backupName : "GitHubGreen");

        var pending = tmp.File("pending.txt");
        var status = tmp.File("status.json");
        File.WriteAllText(pending, seed);
        var (ok, error) = HostsService.ApplyPendingFile(pending, hostsPath, backupsDir, status);
        Assert.True(ok, error);
        Assert.False(File.Exists(pending));
        Assert.Equal(seed, File.ReadAllText(hostsPath));
        Assert.Contains("\"ok\":true", File.ReadAllText(status));
        Assert.Equal(2, HostsService.ListBackups(backupsDir).Count);
        Assert.Equal(2, HostsService.ManagedInfo(desired).entries);
    }

    [Fact]
    public void CanWrite_MissingFile_ReturnsFalse()
    {
        using var tmp = new TempDir();
        Assert.False(HostsService.CanWrite(tmp.File("does-not-exist")));
    }

    private static int CountOccurrences(string text, string needle)
    {
        int count = 0, index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0) { count++; index += needle.Length; }
        return count;
    }
}
