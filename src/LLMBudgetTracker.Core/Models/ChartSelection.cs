namespace LLMBudgetTracker.Core.Models;

public enum MetricKind
{
    Spend,
    Tokens,
    Requests
}

public enum ModelRange
{
    ThisMonth,
    Last28,
    ThisWeek,
    LastWeek
}

/// <summary>
/// Half-open yyyy-MM-dd date range [Start, End).
/// </summary>
public readonly record struct DateKeyRange(string Start, string End)
{
    public bool Contains(string dayKey) =>
        string.CompareOrdinal(dayKey, Start) >= 0 &&
        string.CompareOrdinal(dayKey, End) < 0;
}

public static class ChartSelectionExtensions
{
    public static string ToStorageValue(this MetricKind kind) => kind switch
    {
        MetricKind.Spend => "spend",
        MetricKind.Tokens => "tokens",
        MetricKind.Requests => "requests",
        _ => "spend"
    };

    public static MetricKind ParseMetricKind(string? raw) => raw switch
    {
        "tokens" => MetricKind.Tokens,
        "requests" => MetricKind.Requests,
        _ => MetricKind.Spend
    };

    public static string Label(this MetricKind kind) => kind switch
    {
        MetricKind.Spend => "Spend",
        MetricKind.Tokens => "Tokens",
        MetricKind.Requests => "Requests",
        _ => "Spend"
    };

    public static string ToStorageValue(this ModelRange range) => range switch
    {
        ModelRange.ThisMonth => "thisMonth",
        ModelRange.Last28 => "last28",
        ModelRange.ThisWeek => "thisWeek",
        ModelRange.LastWeek => "lastWeek",
        _ => "thisMonth"
    };

    public static ModelRange ParseModelRange(string? raw) => raw switch
    {
        "last28" => ModelRange.Last28,
        "thisWeek" => ModelRange.ThisWeek,
        "lastWeek" => ModelRange.LastWeek,
        _ => ModelRange.ThisMonth
    };

    public static string Label(this ModelRange range) => range switch
    {
        ModelRange.ThisMonth => "This month",
        ModelRange.Last28 => "Last 28 days",
        ModelRange.ThisWeek => "This week",
        ModelRange.LastWeek => "Last week",
        _ => "This month"
    };

    /// <summary>
    /// Computes the half-open [Start, End) yyyy-MM-dd date range relative to now.
    /// Weeks always run Monday to Sunday regardless of locale.
    /// </summary>
    public static DateKeyRange DateRange(this ModelRange range, DateTimeOffset now, TimeZoneInfo? localTimeZone = null)
    {
        var todayUtc = DailyActivityDateHelpers.LocalCalendarDay(now, localTimeZone);
        var today = DateOnly.FromDateTime(todayUtc.UtcDateTime);
        var newestDayUtc = DailyActivityDateHelpers.DailyActivityEndDate(now, localTimeZone);
        var newestDay = DateOnly.FromDateTime(newestDayUtc.UtcDateTime);

        DateOnly start;
        DateOnly end;

        switch (range)
        {
            case ModelRange.ThisMonth:
                start = new DateOnly(today.Year, today.Month, 1);
                end = start.AddMonths(1);
                break;

            case ModelRange.Last28:
                start = newestDay.AddDays(-27);
                end = newestDay.AddDays(1);
                break;

            case ModelRange.ThisWeek:
            {
                var daysSinceMonday = ((int)today.DayOfWeek + 6) % 7;
                start = today.AddDays(-daysSinceMonday);
                end = start.AddDays(7);
                break;
            }

            case ModelRange.LastWeek:
            {
                var daysSinceMonday = ((int)today.DayOfWeek + 6) % 7;
                end = today.AddDays(-daysSinceMonday);
                start = end.AddDays(-7);
                break;
            }

            default:
                start = new DateOnly(today.Year, today.Month, 1);
                end = start.AddMonths(1);
                break;
        }

        return new DateKeyRange(DayKeyFormatter.FormatDateOnly(start), DayKeyFormatter.FormatDateOnly(end));
    }
}
