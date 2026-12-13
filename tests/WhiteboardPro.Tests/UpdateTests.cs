using System.Runtime.InteropServices;
using System.Security.Cryptography;
using WhiteboardPro.Core.Updates;

namespace WhiteboardPro.Tests;

public class UpdateTests
{
    private static string ReleaseJson(string tag, string x64Digest, bool armDigest = true) => $$"""
    {
      "tag_name": "{{tag}}", "draft": false, "prerelease": false,
      "html_url": "https://github.com/ghall702/SurfaceBoardPro-Native/releases/tag/{{tag}}",
      "body": "Which file do I need?",
      "assets": [
        { "name": "WhiteboardPro-1.2.0-arm64-portable.zip", "browser_download_url": "https://example.invalid/a.zip", "size": 10, "digest": "sha256:{{new string('a', 64)}}" },
        { "name": "WhiteboardPro-1.2.0-arm64-setup.exe", "browser_download_url": "https://example.invalid/arm.exe", "size": 20{{(armDigest ? $", \"digest\": \"sha256:{new string('b', 64)}\"" : "")}} },
        { "name": "WhiteboardPro-1.2.0-x64-setup.exe", "browser_download_url": "https://example.invalid/x64.exe", "size": 30, "digest": "{{x64Digest}}" }
      ]
    }
    """;

    [Fact]
    public void ChecksThisRepositorysReleases() =>
        Assert.Equal("https://api.github.com/repos/ghall702/SurfaceBoardPro-Native/releases/latest", ReleaseInfo.LatestReleaseApi);

    [Fact]
    public void ParsesGitHubRelease_AndPicksTheInstallerForThisMachine()
    {
        var r = ReleaseInfo.Parse(ReleaseJson("v1.2.0", "sha256:" + new string('C', 64)))!;
        Assert.Equal(new Version(1, 2, 0), r.Version);
        Assert.Equal("https://example.invalid/x64.exe", r.InstallerFor(Architecture.X64)!.Url);
        Assert.Equal(new string('c', 64), r.InstallerFor(Architecture.X64)!.Sha256);
        Assert.Equal("https://example.invalid/arm.exe", r.InstallerFor(Architecture.Arm64)!.Url);
        Assert.Null(ReleaseInfo.Parse(ReleaseJson("v1.2.0", "", armDigest: false))!.InstallerFor(Architecture.Arm64));
        Assert.Null(ReleaseInfo.Parse(ReleaseJson("v1.2.0", ""))!.InstallerFor(Architecture.X64));
    }

    [Theory]
    [InlineData("v1.0.14", "1.0.13", true)]
    [InlineData("v1.0.13", "1.0.13", false)]
    [InlineData("v1.0.9", "1.0.13", false)]
    [InlineData("v1.1.0", "1.0.99", true)]
    [InlineData("v2.0.0-beta+abc", "1.9.0", true)]
    public void ComparesVersions(string tag, string current, bool newer)
    {
        var r = ReleaseInfo.Parse(ReleaseJson(tag, "sha256:" + new string('c', 64)))!;
        var v = Version.Parse(current);
        Assert.Equal(newer, r.IsNewerThan(v));
        Assert.Equal(newer, r.IsNewerThan(new Version(v.Major, v.Minor, v.Build, 0)));
    }

    [Fact]
    public void AsksEveryStartUnlessThatVersionWasSkipped()
    {
        var r = ReleaseInfo.Parse(ReleaseJson("v1.3.0", "sha256:" + new string('c', 64)))!;
        Assert.True(r.ShouldOffer(new Version(1, 2, 0), null, userAsked: false));
        Assert.True(r.ShouldOffer(new Version(1, 2, 0), "v1.2.5", userAsked: false));
        Assert.False(r.ShouldOffer(new Version(1, 2, 0), "v1.3.0", userAsked: false));
        Assert.True(r.ShouldOffer(new Version(1, 2, 0), "v1.3.0", userAsked: true));
        Assert.False(r.ShouldOffer(new Version(1, 3, 0), null, userAsked: true));
    }

    [Fact]
    public void RejectsGarbageAndDrafts()
    {
        Assert.Null(ReleaseInfo.Parse("not json"));
        Assert.Null(ReleaseInfo.Parse("""{ "message": "Not Found" }"""));
        Assert.Null(ReleaseInfo.Parse("""{ "tag_name": "nightly", "assets": [] }"""));
        Assert.Null(ReleaseInfo.Parse("""{ "tag_name": "v9.9.9", "draft": true, "assets": [] }"""));
    }

    [Fact]
    public void VerifiesTheDownloadAgainstThePublishedDigest()
    {
        var file = Path.Combine(TestUtil.TempDir(), "setup.exe");
        File.WriteAllBytes(file, [1, 2, 3, 4]);
        var good = Convert.ToHexString(SHA256.HashData(new byte[] { 1, 2, 3, 4 })).ToLowerInvariant();
        Assert.True(ReleaseInfo.Verify(new ReleaseAsset("a", "u", 4, good), file));
        Assert.False(ReleaseInfo.Verify(new ReleaseAsset("a", "u", 4, new string('0', 64)), file));
        Assert.False(ReleaseInfo.Verify(new ReleaseAsset("a", "u", 4, null), file));
    }
}
