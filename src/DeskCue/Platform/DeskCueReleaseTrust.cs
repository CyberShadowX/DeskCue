using System.Net;
using System.Net.Http;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

#if DESKCUE_UPDATER
namespace DeskCue.UpdaterPlatform;
#else
namespace DeskCue.Platform;
#endif

/// <summary>
/// DeskCue publishes unsigned installers. Neither an upstream certificate nor
/// an update feed or mirror can identify the fork's installer. Both processes
/// independently check the current public release over GitHub's HTTPS API.
/// The Windows checks for signed-only facilities remain separate.
/// </summary>
internal static class DeskCueReleaseTrust
{
    private const string ReleaseApi = "https://api.github.com/repos/CyberShadowX/DeskCue/releases/latest";
    private const string Releases = "https://github.com/CyberShadowX/DeskCue/releases/";
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    })
    {
        Timeout = TimeSpan.FromSeconds(15),
        MaxResponseContentBufferSize = 1_048_576
    };

    internal static bool IsUnsignedForkImage(FileStream file, AuthenticodeVerificationResult status)
    {
        // A malformed signature can also yield TRUST_E_NOSIGNATURE. Reject
        // embedded certificate tables, including invalid or truncated ones.
        if (status.WinTrustStatus != AuthenticodeTrustVerifier.TrustENoSignature ||
            status.HasAnyValidAuthenticodeSignature || status.IsTrustedOfficialRelease)
        {
            return false;
        }

        try
        {
            file.Position = 0;
            using var pe = new PEReader(file, PEStreamOptions.LeaveOpen);
            return pe.PEHeaders.PEHeader is { CertificateTableDirectory: { RelativeVirtualAddress: 0, Size: 0 } };
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }

    internal static bool Matches(JsonElement release, string name, string version, string architecture,
        string sha256, long size)
    {
        static string? Text(JsonElement obj, string key) =>
            obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() : null;
        static bool ByActions(JsonElement obj, string property) =>
            obj.TryGetProperty(property, out var actor) && actor.ValueKind == JsonValueKind.Object &&
            Text(actor, "login") == "github-actions[bot]" && actor.TryGetProperty("id", out var id) &&
            id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out long number) && number == 41898282;
        static bool IsFalse(JsonElement obj, string key) =>
            obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.False;

        if (architecture is not ("x64" or "arm64") ||
            !Version.TryParse(version, out var parsed) || parsed.Revision < 0 || parsed.ToString() != version ||
            name != $"DeskCue_Setup_{version}_{architecture}.exe" ||
            size <= 0 || sha256.Length != 64 || !sha256.All(char.IsAsciiHexDigit) ||
            release.ValueKind != JsonValueKind.Object || !IsFalse(release, "draft") || !IsFalse(release, "prerelease") ||
            !ByActions(release, "author") || Text(release, "tag_name") != "v" + version ||
            Text(release, "html_url") != Releases + "tag/v" + version ||
            !release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        bool matched = false;
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object) return false;
            if (Text(asset, "name") != name) continue;
            if (matched || !ByActions(asset, "uploader") || Text(asset, "state") != "uploaded" ||
                Text(asset, "browser_download_url") != $"{Releases}download/v{version}/{name}" ||
                !string.Equals(Text(asset, "digest"), "sha256:" + sha256, StringComparison.OrdinalIgnoreCase) ||
                !asset.TryGetProperty("size", out var bytes) || bytes.ValueKind != JsonValueKind.Number ||
                !bytes.TryGetInt64(out long length) || length != size)
            {
                return false;
            }
            matched = true;
        }
        return matched;
    }

    internal static async Task<bool> PublishedAsync(string name, string version, string sha256, long size,
        CancellationToken cancellationToken)
    {
        string architecture = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X64 => "x64",
            _ => string.Empty
        };
        using var request = new HttpRequestMessage(HttpMethod.Get, ReleaseApi);
        request.Headers.UserAgent.ParseAdd("DeskCue-Release-Verification/1.0");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.CacheControl = new() { NoCache = true };
        using var response = await Client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode != HttpStatusCode.OK) return false;
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken)
                .ConfigureAwait(false), new JsonDocumentOptions { AllowDuplicateProperties = false });
            return Matches(doc.RootElement, name, version, architecture, sha256, size);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool CheckLocalImage(string path, string expectedSha256, out long length)
    {
        length = 0;
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var status = AuthenticodeTrustVerifier.VerifyFile(path, stream.SafeFileHandle);
            if (!IsUnsignedForkImage(stream, status)) return false;
            length = stream.Length;
            stream.Position = 0;
            return string.Equals(Convert.ToHexString(SHA256.HashData(stream)), expectedSha256,
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
