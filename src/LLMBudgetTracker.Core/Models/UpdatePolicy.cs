using System.Globalization;

namespace LLMBudgetTracker.Core.Models;

public sealed record ReleaseInfo(
    string Version,
    DateTimeOffset PublishedAt,
    string? ReleasePageUrl = null,
    string? InstallerAssetName = null,
    string? InstallerDownloadUrl = null,
    string? ChecksumsDownloadUrl = null);

public sealed record AvailableUpdate(
    string Version,
    string CurrentVersion,
    string? ReleasePageUrl = null,
    string? InstallerAssetName = null,
    string? InstallerDownloadUrl = null,
    string? ChecksumsDownloadUrl = null)
{
    public bool CanAutoInstall =>
        !string.IsNullOrWhiteSpace(InstallerDownloadUrl) &&
        !string.IsNullOrWhiteSpace(InstallerAssetName);
}

public static class UpdatePolicy
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);
    public static readonly TimeSpan MinimumReleaseAge = TimeSpan.Zero;
    public static readonly TimeSpan MinimumWakeDelay = TimeSpan.FromSeconds(60);

    private static readonly HashSet<string> TrustedReleaseHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "github.com",
        "api.github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com"
    };

    public static bool IsTrustedReleaseDownloadUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        return string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
               TrustedReleaseHosts.Contains(uri.Host);
    }

    public static string? FindExpectedSha256(string sha256SumsContent, string assetFileName)
    {
        if (string.IsNullOrWhiteSpace(sha256SumsContent) || string.IsNullOrWhiteSpace(assetFileName))
        {
            return null;
        }

        var targetName = assetFileName.Trim();
        foreach (var rawLine in sha256SumsContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;

            var firstSpace = line.IndexOfAny([' ', '\t']);
            if (firstSpace <= 0) continue;

            var hash = line[..firstSpace].Trim();
            var namePart = line[(firstSpace + 1)..].Trim().TrimStart('*');
            if (hash.Length != 64 || !hash.All(IsHexDigit)) continue;

            if (string.Equals(namePart, targetName, StringComparison.OrdinalIgnoreCase))
            {
                return hash.ToLowerInvariant();
            }
        }

        return null;
    }

    private static bool IsHexDigit(char c) =>
        (c is >= '0' and <= '9') ||
        (c is >= 'a' and <= 'f') ||
        (c is >= 'A' and <= 'F');

    public static int[]? ParseVersion(string tag)
    {
        var text = tag.Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
        {
            text = text[1..];
        }

        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var components = text.Split('.');
        var parts = new int[components.Length];
        for (var i = 0; i < components.Length; i++)
        {
            var c = components[i];
            if (c.Length == 0 || !c.All(ch => ch is >= '0' and <= '9'))
            {
                return null;
            }

            if (!int.TryParse(c, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                return null;
            }

            parts[i] = number;
        }

        return parts;
    }

    public static bool IsNewer(int[] lhs, int[] rhs)
    {
        var count = Math.Max(lhs.Length, rhs.Length);
        for (var i = 0; i < count; i++)
        {
            var left = i < lhs.Length ? lhs[i] : 0;
            var right = i < rhs.Length ? rhs[i] : 0;
            if (left != right)
            {
                return left > right;
            }
        }

        return false;
    }

    public static DateTimeOffset? ParseDate(string value)
    {
        if (DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var dto))
        {
            return dto.ToUniversalTime();
        }

        return null;
    }

    public static ReleaseInfo? Release(
        string tagName,
        string publishedAt,
        string? releasePageUrl = null,
        string? installerAssetName = null,
        string? installerDownloadUrl = null,
        string? checksumsDownloadUrl = null)
    {
        if (ParseVersion(tagName) is null)
        {
            return null;
        }

        var date = ParseDate(publishedAt);
        if (date is null) return null;

        var safePageUrl = IsTrustedReleaseDownloadUrl(releasePageUrl) ? releasePageUrl!.Trim() : null;
        var safeInstallerUrl = IsTrustedReleaseDownloadUrl(installerDownloadUrl) ? installerDownloadUrl!.Trim() : null;
        var safeInstallerName = safeInstallerUrl is not null && !string.IsNullOrWhiteSpace(installerAssetName)
            ? installerAssetName.Trim()
            : null;
        var safeChecksumsUrl = IsTrustedReleaseDownloadUrl(checksumsDownloadUrl) ? checksumsDownloadUrl!.Trim() : null;

        return new ReleaseInfo(
            Version: tagName,
            PublishedAt: date.Value,
            ReleasePageUrl: safePageUrl,
            InstallerAssetName: safeInstallerName,
            InstallerDownloadUrl: safeInstallerUrl,
            ChecksumsDownloadUrl: safeChecksumsUrl);
    }

    public static bool IsCheckDue(DateTimeOffset? lastCheck, DateTimeOffset now)
    {
        if (lastCheck is null)
        {
            return true;
        }

        return (now - lastCheck.Value) >= CheckInterval;
    }

    public static AvailableUpdate? AvailableUpdate(
        string currentVersion,
        ReleaseInfo? release,
        string? dismissedVersion,
        DateTimeOffset now)
    {
        if (release is null)
        {
            return null;
        }

        var latest = ParseVersion(release.Version);
        var current = ParseVersion(currentVersion);
        if (latest is null || current is null)
        {
            return null;
        }

        if (!IsNewer(latest, current))
        {
            return null;
        }

        if (MinimumReleaseAge > TimeSpan.Zero && (now - release.PublishedAt) < MinimumReleaseAge)
        {
            return null;
        }

        if (dismissedVersion is not null)
        {
            var dismissed = ParseVersion(dismissedVersion);
            if (dismissed is not null && !IsNewer(latest, dismissed))
            {
                return null;
            }
        }

        return new AvailableUpdate(
            Version: DisplayVersion(latest),
            CurrentVersion: currentVersion,
            ReleasePageUrl: release.ReleasePageUrl,
            InstallerAssetName: release.InstallerAssetName,
            InstallerDownloadUrl: release.InstallerDownloadUrl,
            ChecksumsDownloadUrl: release.ChecksumsDownloadUrl);
    }

    public static DateTimeOffset NextWakeDate(DateTimeOffset? lastCheck, ReleaseInfo? release, DateTimeOffset now)
    {
        var wake = (lastCheck ?? now).Add(CheckInterval);
        if (wake <= now)
        {
            wake = now.Add(CheckInterval);
        }

        if (release is not null && MinimumReleaseAge > TimeSpan.Zero)
        {
            var matureAt = release.PublishedAt.Add(MinimumReleaseAge);
            if (matureAt > now && matureAt < wake)
            {
                wake = matureAt;
            }
        }

        var minWake = now.Add(MinimumWakeDelay);
        return wake > minWake ? wake : minWake;
    }

    private static string DisplayVersion(int[] parts) =>
        string.Join(".", parts.Select(p => p.ToString(CultureInfo.InvariantCulture)));
}
