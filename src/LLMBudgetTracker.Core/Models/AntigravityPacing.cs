using System.Globalization;

namespace LLMBudgetTracker.Core.Models;

/// <summary>
/// Time-based pacing computation for a single Antigravity rolling quota window (5h or weekly).
/// </summary>
public sealed record AntigravityPacing(
    string BucketId,
    double UsedPercent,
    double RemainingPercent,
    double ExpectedUsedPercent,
    double ProjectedUsedPercent,
    double ElapsedFraction,
    bool IsUnused,
    DateTimeOffset? ResetTime,
    TimeSpan? WindowDuration)
{
    private const double UnderPaceMax = 85.0;
    private const double OnTrackMax = 95.0;
    private const double NearLimitMax = 105.0;

    public PacingStatus Status
    {
        get
        {
            if (IsUnused) return PacingStatus.UnderPace;
            if (RemainingPercent <= 0.5) return PacingStatus.OverPace;
            if (RemainingPercent <= 10.0) return PacingStatus.OverPace;
            if (RemainingPercent <= 20.0) return PacingStatus.NearLimit;

            if (WindowDuration is null || ResetTime is null)
            {
                return RemainingPercent >= 50.0 ? PacingStatus.UnderPace : PacingStatus.OnTrack;
            }

            // Early in the window (< 5% elapsed), avoid false alarms from a single prompt.
            if (ElapsedFraction < 0.05)
            {
                if (UsedPercent >= 40.0) return PacingStatus.NearLimit;
                if (UsedPercent >= 20.0) return PacingStatus.OnTrack;
                return PacingStatus.UnderPace;
            }

            if (ProjectedUsedPercent <= UnderPaceMax) return PacingStatus.UnderPace;
            if (ProjectedUsedPercent <= OnTrackMax) return PacingStatus.OnTrack;
            if (ProjectedUsedPercent <= NearLimitMax) return PacingStatus.NearLimit;
            return PacingStatus.OverPace;
        }
    }

    public PacingBarValues ToBarValues() => new(
        Used: UsedPercent,
        Max: 100.0,
        Expected: IsUnused ? 0.0 : ExpectedUsedPercent,
        Projected: IsUnused ? 0.0 : Math.Min(150.0, ProjectedUsedPercent));

    public string SummarySentence(DateTimeOffset now)
    {
        if (IsUnused)
        {
            return "100% ready — rolling window starts on first use.";
        }

        if (RemainingPercent <= 0.5)
        {
            return ResetTime is not null
                ? $"Quota exhausted — resets at {ResetTime.Value.ToLocalTime().ToString("t", CultureInfo.CurrentCulture)}."
                : "Quota exhausted.";
        }

        if (WindowDuration is null || ResetTime is null)
        {
            return $"{RemainingPercent.ToString("F0", CultureInfo.InvariantCulture)}% remaining.";
        }

        var projectedClamped = Math.Min(999.0, Math.Round(ProjectedUsedPercent, MidpointRounding.AwayFromZero));
        return Status switch
        {
            PacingStatus.UnderPace =>
                $"On pace to use ~{projectedClamped.ToString("F0", CultureInfo.InvariantCulture)}% by reset (optimum now: {ExpectedUsedPercent.ToString("F0", CultureInfo.InvariantCulture)}%).",
            PacingStatus.OnTrack =>
                $"Close to ideal pace (~{projectedClamped.ToString("F0", CultureInfo.InvariantCulture)}% projected by reset).",
            PacingStatus.NearLimit =>
                $"Trending near limit (~{projectedClamped.ToString("F0", CultureInfo.InvariantCulture)}% projected before reset).",
            PacingStatus.OverPace =>
                ProjectedExhaustionTime(now) is { } exhaust
                    ? $"High burn rate — could exhaust around {FormatExhaustionTime(exhaust, now)}."
                    : "High burn rate — likely to hit limit before reset.",
            _ => $"{RemainingPercent.ToString("F0", CultureInfo.InvariantCulture)}% remaining."
        };
    }

    public DateTimeOffset? ProjectedExhaustionTime(DateTimeOffset now)
    {
        if (IsUnused || WindowDuration is null || ResetTime is null || ElapsedFraction <= 0.02 || UsedPercent <= 0.5)
        {
            return null;
        }

        if (ProjectedUsedPercent <= 102.0)
        {
            return null;
        }

        var elapsedSeconds = ElapsedFraction * WindowDuration.Value.TotalSeconds;
        var pctPerSecond = UsedPercent / elapsedSeconds;
        if (pctPerSecond <= 0) return null;

        var secondsLeft = Math.Max(0.0, RemainingPercent / pctPerSecond);
        var exhaust = now.AddSeconds(secondsLeft);
        return exhaust < ResetTime.Value ? exhaust : null;
    }

    private static string FormatExhaustionTime(DateTimeOffset exhaust, DateTimeOffset now)
    {
        var localExhaust = exhaust.ToLocalTime();
        var localNow = now.ToLocalTime();
        if (localExhaust.Date == localNow.Date)
        {
            return localExhaust.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        return localExhaust.ToString("MMM d HH:mm", CultureInfo.InvariantCulture);
    }

    public static AntigravityPacing Make(AntigravityQuotaBucket bucket, DateTimeOffset now)
    {
        var usedPct = bucket.UsedPercent;
        var remainingPct = bucket.RemainingPercent;
        var duration = bucket.WindowDuration;

        if (bucket.IsUnused || duration is null || bucket.ResetTime is null)
        {
            return new AntigravityPacing(
                BucketId: bucket.Id,
                UsedPercent: usedPct,
                RemainingPercent: remainingPct,
                ExpectedUsedPercent: 0.0,
                ProjectedUsedPercent: usedPct,
                ElapsedFraction: 0.0,
                IsUnused: bucket.IsUnused,
                ResetTime: bucket.ResetTime,
                WindowDuration: duration);
        }

        var totalSeconds = duration.Value.TotalSeconds;
        var windowStart = bucket.ResetTime.Value - duration.Value;
        var elapsedSeconds = (now - windowStart).TotalSeconds;
        var elapsedFraction = totalSeconds > 0
            ? Math.Clamp(elapsedSeconds / totalSeconds, 0.0, 1.0)
            : 0.0;

        var expectedPct = elapsedFraction * 100.0;
        var projectedPct = elapsedFraction >= 0.05
            ? usedPct / elapsedFraction
            : usedPct;

        return new AntigravityPacing(
            BucketId: bucket.Id,
            UsedPercent: usedPct,
            RemainingPercent: remainingPct,
            ExpectedUsedPercent: expectedPct,
            ProjectedUsedPercent: projectedPct,
            ElapsedFraction: elapsedFraction,
            IsUnused: false,
            ResetTime: bucket.ResetTime,
            WindowDuration: duration);
    }
}
