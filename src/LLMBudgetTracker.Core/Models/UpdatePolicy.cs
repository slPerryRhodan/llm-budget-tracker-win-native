using System.Globalization;

namespace LLMBudgetTracker.Core.Models;

public sealed record ReleaseInfo(string Version, DateTimeOffset PublishedAt);

public sealed record AvailableUpdate(string Version, string CurrentVersion);

public static class UpdatePolicy
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(12);
    public static readonly TimeSpan MinimumReleaseAge = TimeSpan.FromHours(12);
    public static readonly TimeSpan MinimumWakeDelay = TimeSpan.FromSeconds(60);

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

    public static ReleaseInfo? Release(string tagName, string publishedAt)
    {
        if (ParseVersion(tagName) is null)
        {
            return null;
        }

        var date = ParseDate(publishedAt);
        return date is null ? null : new ReleaseInfo(tagName, date.Value);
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

        if ((now - release.PublishedAt) < MinimumReleaseAge)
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

        return new AvailableUpdate(DisplayVersion(latest), currentVersion);
    }

    public static DateTimeOffset NextWakeDate(DateTimeOffset? lastCheck, ReleaseInfo? release, DateTimeOffset now)
    {
        var wake = (lastCheck ?? now).Add(CheckInterval);
        if (wake <= now)
        {
            wake = now.Add(CheckInterval);
        }

        if (release is not null)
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
