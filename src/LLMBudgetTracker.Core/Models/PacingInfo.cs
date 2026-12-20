namespace LLMBudgetTracker.Core.Models;

public enum PacingStatus
{
    UnderPace,
    OnTrack,
    NearLimit,
    OverPace,
    Unknown
}

public static class PacingStatusExtensions
{
    public static string Label(this PacingStatus status) => status switch
    {
        PacingStatus.UnderPace => "On track",
        PacingStatus.OnTrack => "Watch usage",
        PacingStatus.NearLimit => "Near limit",
        PacingStatus.OverPace => "Likely to exceed",
        _ => "Unknown"
    };

    /// <summary>
    /// Semantic hex color string used by both WPF views and tray icon renderer.
    /// </summary>
    public static string HexColor(this PacingStatus status) => status switch
    {
        PacingStatus.UnderPace or PacingStatus.OnTrack => "#22C55E",
        PacingStatus.NearLimit => "#F97316",
        PacingStatus.OverPace => "#EF4444",
        _ => "#6B7280"
    };
}

/// <summary>
/// Computed pacing information derived from BudgetInfo.
/// </summary>
public sealed record PacingInfo(
    double Spend,
    double MaxBudget,
    int DaysRemaining,
    int TotalDays,
    int DaysPassed,
    double ExpectedUse,
    double PredictedTotal)
{
    private const double UnderPaceMax = 0.85;
    private const double OnTrackMax = 0.95;
    private const double NearLimitMax = 1.05;
    private const double OverBudgetMin = 1.02;

    public double PercentageUsed => MaxBudget > 0 ? Math.Min(1.0, Spend / MaxBudget) : 0;

    public bool IsOverPacing => Spend > ExpectedUse;

    /// <summary>Positive = over budget pace; negative = under.</summary>
    public double PacingDelta => Spend - ExpectedUse;

    public double RemainingBudget => Math.Max(MaxBudget - Spend, 0);

    public double SafeDailySpend => RemainingBudget / Math.Max(DaysRemaining, 1);

    public bool IsOverBudget => PredictedTotal > MaxBudget * OverBudgetMin;

    public DateTimeOffset? ProjectedBudgetExhaustDate(DateTimeOffset? now = null)
    {
        if (!IsOverBudget || DaysPassed <= 0)
        {
            return null;
        }

        var dailyRate = Spend / DaysPassed;
        if (dailyRate <= 0)
        {
            return null;
        }

        var daysUntilExhausted = Math.Max(0, MaxBudget - Spend) / dailyRate;
        var reference = now ?? DateTimeOffset.Now;
        return reference.AddDays(Math.Max(0, (int)Math.Ceiling(daysUntilExhausted)));
    }

    public PacingStatus Status
    {
        get
        {
            if (MaxBudget <= 0)
            {
                return PacingStatus.Unknown;
            }

            var ratio = PredictedTotal / MaxBudget;
            if (ratio <= UnderPaceMax) return PacingStatus.UnderPace;
            if (ratio <= OnTrackMax) return PacingStatus.OnTrack;
            if (ratio <= NearLimitMax) return PacingStatus.NearLimit;
            return PacingStatus.OverPace;
        }
    }

    public static PacingInfo? Make(BudgetInfo info, DateTimeOffset now, TimeZoneInfo? localTimeZone = null)
    {
        if (info.MaxBudget is not > 0 ||
            info.BudgetResetAt is null ||
            info.BudgetDuration is null)
        {
            return null;
        }

        var totalDays = BudgetDuration.Days(info.BudgetDuration);
        if (totalDays is null)
        {
            return null;
        }

        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var resetLocal = TimeZoneInfo.ConvertTime(info.BudgetResetAt.Value, tz);
        var nowLocal = TimeZoneInfo.ConvertTime(now, tz);

        var startLocal = resetLocal.AddDays(-totalDays.Value);
        var rawDaysPassed = (int)Math.Floor((nowLocal - startLocal).TotalDays);
        var daysPassed = Math.Min(Math.Max(1, rawDaysPassed), totalDays.Value);
        var rawDaysRemaining = (int)Math.Floor((resetLocal - nowLocal).TotalDays);
        var daysRemaining = Math.Max(0, rawDaysRemaining);

        var expectedUse = info.MaxBudget.Value * ((double)daysPassed / totalDays.Value);
        var dailyRate = info.Spend / daysPassed;
        var predictedTotal = dailyRate * totalDays.Value;

        return new PacingInfo(
            Spend: info.Spend,
            MaxBudget: info.MaxBudget.Value,
            DaysRemaining: daysRemaining,
            TotalDays: totalDays.Value,
            DaysPassed: daysPassed,
            ExpectedUse: expectedUse,
            PredictedTotal: predictedTotal);
    }
}
