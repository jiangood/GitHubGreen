using Xunit;

namespace GitHubGreen.Core.Tests;

public sealed class CoreLogicTests
{
    [Theory]
    [InlineData("https://mirror.example.com", "https://mirror.example.com/{url}")]
    [InlineData("https://mirror.example.com/", "https://mirror.example.com/{url}")]
    [InlineData("https://mirror.example.com/proxy?u={url}", "https://mirror.example.com/proxy?u={url}")]
    public void NormalizeTemplate_AppendsPlaceholderWhenMissing(string input, string expected)
    {
        Assert.Equal(expected, MirrorLogic.NormalizeTemplate(input));
    }

    [Theory]
    [InlineData("")]
    [InlineData("bad://mirror.example.com/{url}")]
    [InlineData("https://user:token@mirror.example.com/{url}")]
    [InlineData("https://mirror.example.com/{url} with space")]
    public void NormalizeTemplate_RejectsInvalidInput(string input)
    {
        Assert.Throws<ArgumentException>(() => MirrorLogic.NormalizeTemplate(input));
    }

    [Fact]
    public void BuildMirrors_KeepsBuiltinsAndDeduplicatesCustom()
    {
        var previous = new List<Mirror>
        {
            new() { Id = "gh-proxy-org", Template = "https://gh-proxy.org/{url}", Ok = true, LatencyMs = 42, TestedAt = 1 },
        };
        var mirrors = MirrorLogic.BuildMirrors(
            new[] { "https://my.mirror.example.com", "https://my.mirror.example.com/{url}", "# comment" },
            previous);
        Assert.Equal(MirrorLogic.Builtins.Length + 1, mirrors.Count);
        var builtin = mirrors.Single(m => m.Id == "gh-proxy-org");
        Assert.True(builtin.Ok);
        Assert.Equal(42, builtin.LatencyMs);
        Assert.Equal(1, mirrors.Count(m => !m.Builtin));
        Assert.Equal("https://my.mirror.example.com/{url}", mirrors.Single(m => !m.Builtin).Template);
    }

    [Fact]
    public void ConvertUrl_ReturnsMirrorCandidatesAndDirectFallback()
    {
        var mirrors = MirrorLogic.BuildMirrors(Array.Empty<string>(), Array.Empty<Mirror>());
        mirrors[1] = new Mirror { Id = mirrors[1].Id, Name = mirrors[1].Name, Template = mirrors[1].Template, Builtin = true, Ok = true, LatencyMs = 77 };

        var result = MirrorLogic.ConvertUrl("github.com/octocat/Hello-World/archive/refs/heads/master.zip", mirrors);
        Assert.True(result.IsGitHub);
        Assert.Equal("github.com", result.TargetHost);
        Assert.Equal("https://github.com/octocat/Hello-World/archive/refs/heads/master.zip", result.Input);
        Assert.Equal(mirrors.Count + 1, result.Candidates.Count);
        Assert.Equal(mirrors[1].Id, result.Candidates[result.Recommended].MirrorId);
        var direct = result.Candidates[result.Candidates.Count - 1];
        Assert.True(direct.Direct);
        Assert.True(direct.Available);
        Assert.Contains("https://github.com/", direct.Url);
    }

    [Fact]
    public void ConvertUrl_NonGitHubHost_OnlyDirect()
    {
        var mirrors = MirrorLogic.BuildMirrors(Array.Empty<string>(), Array.Empty<Mirror>());
        var result = MirrorLogic.ConvertUrl("https://example.com/file.zip", mirrors);
        Assert.False(result.IsGitHub);
        Assert.Single(result.Candidates);
        Assert.Equal(0, result.Recommended);
        Assert.True(result.Candidates[0].Direct);
    }

    [Theory]
    [InlineData("https://user:secret@github.com/o/r/archive.zip")]
    [InlineData("ftp://github.com/o/r/archive.zip")]
    [InlineData("")]
    public void ConvertUrl_RejectsUnsafeLinks(string url)
    {
        var mirrors = MirrorLogic.BuildMirrors(Array.Empty<string>(), Array.Empty<Mirror>());
        Assert.Throws<ArgumentException>(() => MirrorLogic.ConvertUrl(url, mirrors));
    }

    [Theory]
    [InlineData("https://github.com/owner/repo/releases/download/v1.0.0/tool.zip", "tool.zip")]
    [InlineData("https://example.com/", "github-download")]
    [InlineData("https://example.com/a%20b.zip", "a b.zip")]
    public void FileNameFromUrl_ProducesSafeName(string url, string expected)
    {
        Assert.Equal(expected, DownloadManager.FileNameFromUrl(MirrorLogic.NormalizeUserUrl(url)));
    }

    [Theory]
    [InlineData("..", "github-download")]
    [InlineData("CON", "_CON")]
    [InlineData("a<b>:c|d?.txt", "a_b__c_d_.txt")]
    public void SanitizeFilename_HandlesReservedNames(string input, string expected)
    {
        Assert.Equal(expected, DownloadManager.SanitizeFilename(input));
    }

    [Fact]
    public void VersionToNumber_ComparesSemanticVersions()
    {
        Assert.True(NetUtil.VersionToNumber("v2.0.0") > NetUtil.VersionToNumber("1.9.9"));
        Assert.True(NetUtil.VersionToNumber("1.10.0") > NetUtil.VersionToNumber("1.9.9"));
        Assert.Equal(NetUtil.VersionToNumber("2.0.0-beta.1"), NetUtil.VersionToNumber("2.0.0"));
        Assert.Equal(0, NetUtil.VersionToNumber(""));
    }

    [Theory]
    [InlineData("140.82.112.3", true)]
    [InlineData("256.1.1.1", false)]
    [InlineData("1.2.3", false)]
    [InlineData("not-an-ip", false)]
    public void IsIpv4_ValidatesAddresses(string value, bool expected)
    {
        Assert.Equal(expected, NetUtil.IsIpv4(value));
    }

    [Fact]
    public void UpdateService_DetectsNewerVersionsAndChecksums()
    {
        Assert.True(UpdateService.IsNewer("2.0.1", "2.0.0"));
        Assert.False(UpdateService.IsNewer("2.0.0", "2.0.0"));
        Assert.False(UpdateService.IsNewer("v1.2.0", "2.0.0"));
        Assert.True(UpdateService.IsNewer("v2.0.0", "1.2.0"));
        var sums = "ABCdef0123  GitHubGreen-2.0.0-windows-amd64.zip\r\n*other  other.bin\n";
        Assert.Equal("abcdef0123", UpdateService.FindChecksum(sums, "GitHubGreen-2.0.0-windows-amd64.zip"));
        Assert.Null(UpdateService.FindChecksum(sums, "missing.zip"));
    }

    [Fact]
    public void UpdateService_PicksWindowsAssetAndChecksumsUrl()
    {
        var root = Json.Parse("""
        {
          "assets": [
            { "name": "GitHubGreen-2.0.0-android.apk", "browser_download_url": "https://example.com/app.apk" },
            { "name": "SHA256SUMS.txt", "browser_download_url": "https://example.com/SHA256SUMS.txt" },
            { "name": "GitHubGreen-2.0.0-windows-amd64.zip", "browser_download_url": "https://example.com/app.zip" }
          ]
        }
        """);
        Assert.True(root.TryGetProperty("assets", out var assets));
        var asset = UpdateService.PickWindowsAsset(assets, out var sumsUrl);
        Assert.Equal("https://example.com/app.zip", asset);
        Assert.Equal("https://example.com/SHA256SUMS.txt", sumsUrl);
    }

    [Fact]
    public void Json_RoundTripsUnicodeEscapesAndCamelCase()
    {
        var text = Json.Serialize(new { HelloWorld = "你好\n\"x\"\\", Number = 42, Nested = new[] { 1, 2 } });
        Assert.Contains("\"helloWorld\"", text);
        Assert.Contains("42", text);
        var parsed = Json.Parse(text);
        Assert.True(parsed.TryGetProperty("helloWorld", out var hw));
        Assert.Equal("你好\n\"x\"\\", hw.AsString());
        Assert.True(parsed.TryGetProperty("nested", out var nested));
        Assert.True(nested.IsArray);
        Assert.Equal(2, nested.Items.Count);
        Assert.Equal(2, nested.Items[1].AsInt());
        var back = Json.Deserialize<Dictionary<string, string>>("{\"a\":\"b\"}");
        Assert.NotNull(back);
        Assert.Equal("b", back!["a"]);
    }

    [Fact]
    public void GitService_ExposesExpectedDomainsAndKeys()
    {
        Assert.Equal(8, GitService.Domains.Length);
        Assert.Equal("http.https://github.com.proxy", GitService.KeyFor("github.com"));
        using var tmp = new TempDir();
        var info = GitService.Detect(tmp.Path, "http://127.0.0.1:17999");
        Assert.Equal("http://127.0.0.1:17999", info.ProxyUrl);
        Assert.False(info.BackedUp);
        Assert.Equal(8, info.Domains.Count);
        Assert.False(info.Managed);
    }
}
