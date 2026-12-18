using Xunit;

namespace GitHubGreen.Core.Tests;

public sealed class CoreLogicTests
{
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
    public void UpdateService_DetectsNewerVersions()
    {
        Assert.True(UpdateService.IsNewer("2.0.1", "2.0.0"));
        Assert.False(UpdateService.IsNewer("2.0.0", "2.0.0"));
        Assert.False(UpdateService.IsNewer("v1.2.0", "2.0.0"));
        Assert.True(UpdateService.IsNewer("v2.0.0", "1.2.0"));
    }

    [Fact]
    public void UpdateService_PicksWindowsAssetAndDownloadUrl()
    {
        var root = Json.Parse("""
        {
          "assets": [
            { "name": "GitHubGreen-2.0.0-android.apk", "browser_download_url": "https://example.com/app.apk" },
            { "name": "SHA256SUMS.txt", "browser_download_url": "https://example.com/SHA256SUMS.txt" },
            { "name": "GitHubGreen-2.0.0-windows-amd64.zip", "browser_download_url": "https://example.com/app.zip" },
            { "name": "GitHubGreen-2.0.0.exe", "browser_download_url": "https://example.com/GitHubGreen-2.0.0.exe" }
          ]
        }
        """);
        Assert.True(root.TryGetProperty("assets", out var assets));
        var asset = UpdateService.PickWindowsAsset(assets);
        Assert.Equal("https://example.com/GitHubGreen-2.0.0.exe", asset);

        Assert.Equal("https://example.com/GitHubGreen-2.0.0.exe", UpdateService.GetDownloadUrl(new UpdateInfo
        {
            AssetUrl = "https://example.com/GitHubGreen-2.0.0.exe",
            ReleaseUrl = "https://example.com/release",
        }));
        Assert.Equal("https://example.com/release", UpdateService.GetDownloadUrl(new UpdateInfo
        {
            AssetUrl = "file:///c:/evil.exe",
            ReleaseUrl = "https://example.com/release",
        }));
        Assert.Null(UpdateService.GetDownloadUrl(new UpdateInfo { AssetUrl = "javascript:alert(1)" }));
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
}
