using System.Globalization;

namespace LLMBudgetTracker.Core.Models;

public enum ProviderKind
{
    LiteLLM,
    Antigravity
}

public static class ProviderKindExtensions
{
    public static string ToStorageValue(this ProviderKind kind) => kind switch
    {
        ProviderKind.Antigravity => "antigravity",
        _ => "litellm"
    };

    public static ProviderKind Parse(string? value) => value switch
    {
        "antigravity" => ProviderKind.Antigravity,
        _ => ProviderKind.LiteLLM
    };

    public static string Label(this ProviderKind kind) => kind switch
    {
        ProviderKind.Antigravity => "Antigravity",
        _ => "LiteLLM"
    };
}

public enum AntigravityTrayMode
{
    SingleAutoMostConstrained,
    SinglePinnedBucket,
    SeparateIconPerMetric
}

public static class AntigravityTrayModeExtensions
{
    public static string ToStorageValue(this AntigravityTrayMode mode) => mode switch
    {
        AntigravityTrayMode.SinglePinnedBucket => "pinned",
        AntigravityTrayMode.SeparateIconPerMetric => "perMetric",
        _ => "auto"
    };

    public static AntigravityTrayMode Parse(string? value) => value switch
    {
        "pinned" => AntigravityTrayMode.SinglePinnedBucket,
        "perMetric" => AntigravityTrayMode.SeparateIconPerMetric,
        _ => AntigravityTrayMode.SingleAutoMostConstrained
    };

    public static string Label(this AntigravityTrayMode mode) => mode switch
    {
        AntigravityTrayMode.SinglePinnedBucket => "Single icon (pinned bucket)",
        AntigravityTrayMode.SeparateIconPerMetric => "Separate icon per metric",
        _ => "Single icon (most constrained)"
    };
}

public static class FloatingMetricKeys
{
    public const string LiteLLM = "litellm";
    public const string Gemini5h = "gemini-5h";
    public const string GeminiWeekly = "gemini-weekly";
    public const string ThirdParty5h = "3p-5h";
    public const string ThirdPartyWeekly = "3p-weekly";

    public static readonly IReadOnlyList<string> AllOrdered =
    [
        LiteLLM,
        Gemini5h,
        GeminiWeekly,
        ThirdParty5h,
        ThirdPartyWeekly
    ];

    public static string ShortLabel(string metricKey) => metricKey switch
    {
        LiteLLM => "LLM",
        Gemini5h => "5h",
        GeminiWeekly => "Wk",
        ThirdParty5h => "3P5",
        ThirdPartyWeekly => "3PW",
        _ => metricKey.Length <= 4 ? metricKey : metricKey[..4]
    };

    public static string TrayBadge(string metricKey) => metricKey switch
    {
        LiteLLM => "$",
        Gemini5h => "5h",
        GeminiWeekly => "W",
        ThirdParty5h => "3P",
        ThirdPartyWeekly => "3W",
        _ => "G"
    };

    public static string DisplayName(string metricKey) => metricKey switch
    {
        LiteLLM => "LiteLLM Budget",
        Gemini5h => "Gemini 5-Hour Limit",
        GeminiWeekly => "Gemini Weekly Limit",
        ThirdParty5h => "Claude/GPT 5-Hour Limit",
        ThirdPartyWeekly => "Claude/GPT Weekly Limit",
        _ => metricKey
    };
}

/// <summary>
/// A single row rendered inside the unified floating mini widget.
/// </summary>
public sealed record FloatingWidgetRow(
    string MetricKey,
    string ShortLabel,
    string DisplayText,
    double Progress,
    PacingStatus PacingStatus,
    bool IsError,
    bool HasProgress,
    ProviderKind Provider);

/// <summary>
/// A single quota bucket from `agy usage --json` (e.g., gemini-5h, gemini-weekly, 3p-5h, 3p-weekly).
/// </summary>
public sealed record AntigravityQuotaBucket(
    string Id,
    string Name,
    string Window,
    double RemainingFraction,
    DateTimeOffset? ResetTime,
    string? Description)
{
    public double ClampedRemaining => Math.Clamp(RemainingFraction, 0.0, 1.0);
    public double UsedFraction => Math.Clamp(1.0 - ClampedRemaining, 0.0, 1.0);
    public double RemainingPercent => ClampedRemaining * 100.0;
    public double UsedPercent => UsedFraction * 100.0;

    /// <summary>
    /// True when the bucket is completely full and no rolling reset window has started.
    /// </summary>
    public bool IsUnused => ClampedRemaining >= 0.9999 && ResetTime is null;

    public TimeSpan? WindowDuration => Window.ToLowerInvariant() switch
    {
        "5h" => TimeSpan.FromHours(5),
        "weekly" or "7d" or "1w" => TimeSpan.FromDays(7),
        "daily" or "24h" or "1d" => TimeSpan.FromDays(1),
        _ => null
    };

    public string ShortWindowLabel => Window.ToLowerInvariant() switch
    {
        "5h" => "5-hour limit",
        "weekly" or "7d" or "1w" => "Weekly limit",
        "daily" or "24h" or "1d" => "Daily limit",
        _ => Name
    };

    public string FormatPercent(bool showRemaining)
    {
        var pct = showRemaining ? RemainingPercent : UsedPercent;
        return $"{Math.Round(pct, MidpointRounding.AwayFromZero).ToString("F0", CultureInfo.InvariantCulture)}%";
    }

    public string FormatCompactPercent(bool showRemaining)
    {
        var pct = (int)Math.Round(showRemaining ? RemainingPercent : UsedPercent, MidpointRounding.AwayFromZero);
        if (pct >= 100) return "100";
        return $"{Math.Max(0, pct).ToString(CultureInfo.InvariantCulture)}%";
    }

    public string FormatResetCountdown(DateTimeOffset now)
    {
        if (ResetTime is null)
        {
            return IsUnused ? "Full · timer starts on first use" : "Reset time unavailable";
        }

        var delta = ResetTime.Value - now;
        if (delta <= TimeSpan.Zero)
        {
            return "Resetting now";
        }

        if (delta.TotalDays >= 1.0)
        {
            var days = (int)delta.TotalDays;
            var hours = delta.Hours;
            return hours > 0
                ? $"Resets in {days.ToString(CultureInfo.InvariantCulture)}d {hours.ToString(CultureInfo.InvariantCulture)}h"
                : $"Resets in {days.ToString(CultureInfo.InvariantCulture)}d";
        }

        if (delta.TotalHours >= 1.0)
        {
            var hours = (int)delta.TotalHours;
            var mins = delta.Minutes;
            return mins > 0
                ? $"Resets in {hours.ToString(CultureInfo.InvariantCulture)}h {mins.ToString(CultureInfo.InvariantCulture)}m"
                : $"Resets in {hours.ToString(CultureInfo.InvariantCulture)}h";
        }

        var minutes = Math.Max(1, (int)Math.Ceiling(delta.TotalMinutes));
        return $"Resets in {minutes.ToString(CultureInfo.InvariantCulture)}m";
    }
}

/// <summary>
/// A model quota group from `agy usage --json` (e.g., "Gemini Models", "Claude and GPT models").
/// </summary>
public sealed record AntigravityQuotaGroup(
    string Name,
    string Description,
    IReadOnlyList<string> Models,
    IReadOnlyList<AntigravityQuotaBucket> Buckets)
{
    public bool IsUnused => Buckets.Count > 0 && Buckets.All(b => b.IsUnused);

    public bool IsGeminiGroup =>
        Name.Contains("Gemini", StringComparison.OrdinalIgnoreCase) ||
        Buckets.Any(b => b.Id.StartsWith("gemini", StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Full parsed snapshot returned by `agy usage --json` plus active CLI model metadata.
/// </summary>
public sealed record AntigravityUsageSnapshot(
    DateTimeOffset CapturedAt,
    string Description,
    IReadOnlyList<AntigravityQuotaGroup> Groups,
    string? ActiveModel,
    string? InformationalSummary = null)
{
    public IReadOnlyList<AntigravityQuotaBucket> AllBuckets =>
        Groups.SelectMany(g => g.Buckets).ToList();

    public AntigravityQuotaBucket? FindBucket(string bucketId) =>
        Groups.SelectMany(g => g.Buckets)
            .FirstOrDefault(b => string.Equals(b.Id, bucketId, StringComparison.OrdinalIgnoreCase));

    public AntigravityQuotaBucket? MostConstrainedBucket()
    {
        var all = AllBuckets;
        if (all.Count == 0) return null;

        // Prefer actively-consumed buckets (< 100% or with a reset_time) so untouched 100% 3P groups don't hide Gemini activity.
        var active = all.Where(b => !b.IsUnused).ToList();
        var pool = active.Count > 0 ? active : all;
        return pool
            .OrderBy(b => b.ClampedRemaining)
            .ThenBy(b => b.WindowDuration ?? TimeSpan.MaxValue)
            .First();
    }
}

/// <summary>
/// A single model + effort variant returned by `agy models`.
/// </summary>
public sealed record AntigravityModelVariant(
    string Id,
    string DisplayName,
    string Family,
    string? EffortLevel);

/// <summary>
/// Compact encrypted history entry stored in %LOCALAPPDATA%\LLMBudgetTracker\store\.
/// </summary>
public sealed record AntigravityHistoryEntry(
    DateTimeOffset CapturedAtUtc,
    IReadOnlyDictionary<string, double> RemainingFractions,
    IReadOnlyDictionary<string, DateTimeOffset?> ResetTimesUtc);

public sealed record AntigravityCliUsageResult(
    AntigravityUsageSnapshot Snapshot,
    string RawJson,
    string ResolvedCliPath);

public sealed record AntigravityCliTestResult(
    bool Success,
    string Message,
    string? ResolvedCliPath,
    int GroupCount,
    int BucketCount,
    string? ActiveModel);

public sealed record PacingBarValues(
    double Used,
    double Max,
    double Expected,
    double Projected);
