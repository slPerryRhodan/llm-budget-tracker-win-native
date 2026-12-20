namespace LLMBudgetTracker.Core.Models;

public readonly record struct DailySpendAmount(DateTimeOffset Date, double Amount);

public static class BudgetPeriod
{
    public static DateTimeOffset? PeriodStart(BudgetInfo info, TimeZoneInfo? localTimeZone = null)
    {
        if (info.BudgetResetAt is null || info.BudgetDuration is null)
        {
            return null;
        }

        var days = BudgetDuration.Days(info.BudgetDuration);
        if (days is null)
        {
            return null;
        }

        var utcStart = info.BudgetResetAt.Value.ToUniversalTime().AddDays(-days.Value);
        return DailyActivityDateHelpers.LocalMidnightOfUtcDay(utcStart, localTimeZone);
    }

    public static IReadOnlyList<DailySpendAmount> SafeSpendLine(
        BudgetInfo? info,
        IReadOnlyList<DailySpendAmount> dailySpend,
        DateTimeOffset? periodStart,
        DateTimeOffset now,
        TimeZoneInfo? localTimeZone = null)
    {
        if (info?.MaxBudget is not > 0 ||
            info.BudgetResetAt is null ||
            periodStart is null)
        {
            return [];
        }

        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var maxBudget = info.MaxBudget.Value;
        var today = LocalStartOfDay(now, tz);
        var windowEnd = AddLocalDays(today, 1, tz);
        var billingStart = LocalStartOfDay(periodStart.Value, tz);
        var daysInWindow = (int)(windowEnd.Date - billingStart.Date).TotalDays;
        if (daysInWindow <= 0)
        {
            return [];
        }

        var spendByDay = new Dictionary<DateOnly, double>();
        foreach (var entry in dailySpend)
        {
            var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(entry.Date, tz).Date);
            spendByDay[localDate] = entry.Amount;
        }

        var cumulativeSpend = 0.0;
        var line = new List<DailySpendAmount>(daysInWindow);
        var billingEndDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(info.BudgetResetAt.Value, tz).Date);
        var todayDate = DateOnly.FromDateTime(today.Date);

        for (var dayOffset = 0; dayOffset < daysInWindow; dayOffset++)
        {
            var date = AddLocalDays(billingStart, dayOffset, tz);
            var currentDate = DateOnly.FromDateTime(date.Date);
            var daysRemainingInPeriod = Math.Max(billingEndDate.DayNumber - currentDate.DayNumber, 1);
            var remainingBudget = Math.Max(maxBudget - cumulativeSpend, 0);
            var safeAmount = remainingBudget / daysRemainingInPeriod;
            line.Add(new DailySpendAmount(date, safeAmount));

            if (currentDate < todayDate)
            {
                cumulativeSpend += spendByDay.GetValueOrDefault(currentDate, 0);
            }
            else
            {
                cumulativeSpend += safeAmount;
            }
        }

        return line;
    }

    private static DateTimeOffset LocalStartOfDay(DateTimeOffset instant, TimeZoneInfo tz)
    {
        var local = TimeZoneInfo.ConvertTime(instant, tz);
        var midnight = new DateTime(local.Year, local.Month, local.Day, 0, 0, 0, DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(midnight))
        {
            midnight = midnight.AddHours(1);
        }

        return new DateTimeOffset(midnight, tz.GetUtcOffset(midnight));
    }

    private static DateTimeOffset AddLocalDays(DateTimeOffset localMidnight, int days, TimeZoneInfo tz)
    {
        var next = localMidnight.DateTime.Date.AddDays(days);
        var midnight = new DateTime(next.Year, next.Month, next.Day, 0, 0, 0, DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(midnight))
        {
            midnight = midnight.AddHours(1);
        }

        return new DateTimeOffset(midnight, tz.GetUtcOffset(midnight));
    }
}
