using DeskCue.Models;

namespace DeskCue.Services;

internal static class UpdateDownloadRoutes
{
    // Prefer two operators before trying another entrance to the same service.
    private static readonly string[] PublicHosts = ["gh-proxy.org", "ghfast.top", "v4.gh-proxy.org"];

    internal static bool IsChinaRegion()
    {
        try
        {
            return string.Equals(Windows.System.UserProfile.GlobalizationPreferences.HomeGeographicRegion,
                "CN", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal static List<Uri> ForInstaller(AppUpdateManifest manifest, Uri origin, bool china, string architecture)
    {
        List<Uri> routes = [origin];
        if (!china || origin.Scheme != "https" || origin.Host != "github.com" || !origin.IsDefaultPort ||
            origin.UserInfo.Length != 0 || origin.Query.Length != 0 || origin.Fragment.Length != 0 ||
            !origin.AbsolutePath.StartsWith("/CyberShadowX/DeskCue/releases/download/", StringComparison.OrdinalIgnoreCase))
            return routes;

        // Only mirror this fork's public GitHub asset. The upstream site's
        // regional installers are a separate application with a different publisher.
        foreach (string host in (IEnumerable<string>?)manifest.ChinaMirrorHosts ?? PublicHosts)
        {
            if (PublicHosts.Contains(host, StringComparer.Ordinal) && !routes.Any(route => route.Host == host))
                routes.Add(new Uri($"https://{host}/{origin.AbsoluteUri}"));
        }
        return routes;
    }

    internal static bool IsSlow(long windowBytes, TimeSpan elapsed, long? remaining)
    {
        if (elapsed.TotalSeconds < 20 || remaining is not > 0) return false;
        double bytesPerSecond = windowBytes / elapsed.TotalSeconds;
        return bytesPerSecond < 150 * 1024 && remaining > 60 * bytesPerSecond;
    }
}
