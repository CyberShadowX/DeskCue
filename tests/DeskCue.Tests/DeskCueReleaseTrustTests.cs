using System.Text.Json;
using DeskCue.Platform;

namespace DeskCue.Tests;

public sealed class DeskCueReleaseTrustTests
{
    private const string Version = "1.6.3.7";
    private const string Asset = "DeskCue_Setup_1.6.3.7_x64.exe";
    private const string Digest = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string Publisher = """{"id":41898282,"login":"github-actions[bot]"}""";
    private const string FileMetadata = $$"""
        {"name":"{{Asset}}","browser_download_url":"https://github.com/CyberShadowX/DeskCue/releases/download/v{{Version}}/{{Asset}}",
         "digest":"sha256:{{Digest}}","size":12345,"state":"uploaded","uploader":{{Publisher}}}
        """;
    private const string Release = $$"""
        {"draft":false,"prerelease":false,"tag_name":"v{{Version}}","author":{{Publisher}},
         "html_url":"https://github.com/CyberShadowX/DeskCue/releases/tag/v{{Version}}","assets":[{{FileMetadata}}]}
        """;

    private static bool Matches(string json, string name = Asset, string version = Version,
        string digest = Digest, long size = 12345, string architecture = "x64")
    {
        using var doc = JsonDocument.Parse(json);
        return DeskCueReleaseTrust.Matches(doc.RootElement, name, version, architecture, digest, size);
    }

    [Fact]
    public void OnlyExactCurrentForkAssetsMatch()
    {
        Assert.True(Matches(Release, digest: Digest.ToUpperInvariant()));
        Assert.True(Matches(Release.Replace("x64", "arm64"), Asset.Replace("x64", "arm64"), architecture: "arm64"));
        Assert.False(Matches(Release, architecture: "arm64"));
        Assert.False(Matches(Release, digest: new string('0', 64)));
        Assert.False(Matches(Release, size: 12346));
        Assert.False(Matches(Release, version: "1.6.2.7"));
        Assert.False(Matches(Release, name: "another.exe"));
        Assert.False(Matches(Release.Replace(FileMetadata, FileMetadata + "," + FileMetadata)));
        Assert.False(Matches(Release.Replace(FileMetadata, "")));
        Assert.False(Matches(Release.Replace(Version, "1.6.3"), Asset.Replace(Version, "1.6.3"), "1.6.3"));
    }

    [Theory]
    [InlineData("41898282", "41898283")]
    [InlineData("github-actions[bot]", "someone")]
    [InlineData("CyberShadowX/DeskCue", "Tianyu199509/DeskBox")]
    [InlineData("/download/", "/alt/")]
    [InlineData("sha256:", "sha1:")]
    [InlineData("uploaded", "pending")]
    [InlineData("\"draft\":false", "\"draft\":true")]
    [InlineData("\"prerelease\":false", "\"prerelease\":true")]
    [InlineData("\"uploader\"", "\"publisher\"")]
    [InlineData("\"author\"", "\"publisher\"")]
    [InlineData("\"tag_name\"", "\"name\"")]
    [InlineData("\"size\":12345", "\"size\":null")]
    public void RejectsMismatchedPublishersAndMetadata(string original, string replacement)
    {
        Assert.False(Matches(Release.Replace(original, replacement)));
    }

    [Fact]
    public void NeitherAnUpstreamSignatureNorUnsignedBytesEstablishForkProvenance()
    {
        using var file = File.OpenRead(typeof(DeskCueReleaseTrustTests).Assembly.Location);
        var signed = new AuthenticodeVerificationResult(true, true, 0, "Tianyu Zhu", null, "");
        Assert.False(DeskCueReleaseTrust.IsUnsignedForkImage(file, signed));
        var bad = new AuthenticodeVerificationResult(false, false, AuthenticodeTrustVerifier.TrustEBadDigest, null, null, "invalid");
        Assert.False(DeskCueReleaseTrust.IsUnsignedForkImage(file, bad));
        var unsigned = bad with { WinTrustStatus = AuthenticodeTrustVerifier.TrustENoSignature };
        Assert.True(DeskCueReleaseTrust.IsUnsignedForkImage(file, unsigned));
        using var nonImage = File.OpenRead(TestPaths.FromRepository("global.json"));
        Assert.False(DeskCueReleaseTrust.IsUnsignedForkImage(nonImage, unsigned));
        Assert.False(Matches("{}"));
    }
}
