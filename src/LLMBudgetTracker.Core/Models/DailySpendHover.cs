using System.Globalization;

namespace LLMBudgetTracker.Core.Models;

public sealed record SpendPoint(string Id, DateTimeOffset Date, double Amount);

public sealed record DailySpendHoverValue(DateTimeOffset Day, double Amount);

public static class DailySpendHover
{
    public static SpendPoint? NearestPoint(DateTimeOffset date, IReadOnlyList<SpendPoint> points, TimeZoneInfo? localTimeZone = null)
    {
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var targetDate = TimeZoneInfo.ConvertTime(date, tz).Date;
        return points.FirstOrDefault(p => TimeZoneInfo.ConvertTime(p.Date, tz).Date == targetDate);
    }

    public static DailySpendHoverValue? ValueAt(DateTimeOffset date, IReadOnlyList<SpendPoint> points, TimeZoneInfo? localTimeZone = null)
    {
        if (points.Count == 0)
        {
            return null;
        }

        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var targetLocalDate = TimeZoneInfo.ConvertTime(date, tz).Date;
        var dayStart = StartOfLocalDay(targetLocalDate, tz);

        var point = NearestPoint(date, points, tz);
        if (point is not null)
        {
            return new DailySpendHoverValue(dayStart, point.Amount);
        }

        var days = points.Select(p => TimeZoneInfo.ConvertTime(p.Date, tz).Date).ToList();
        var first = days.Min();
        var last = days.Max();
        if (targetLocalDate < first || targetLocalDate > last)
        {
            return null;
        }

        return new DailySpendHoverValue(dayStart, 0);
    }

    public static string AmountText(double amount)
    {
        var normalized = amount == 0 ? 0.0 : amount;
        return $"${normalized.ToString("F2", CultureInfo.InvariantCulture)}";
    }

    private static DateTimeOffset StartOfLocalDay(DateTime localDate, TimeZoneInfo tz)
    {
        var midnight = new DateTime(localDate.Year, localDate.Month, localDate.Day, 0, 0, 0, DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(midnight))
        {
            midnight = midnight.AddHours(1);
        }

        return new DateTimeOffset(midnight, tz.GetUtcOffset(midnight));
    }
}
