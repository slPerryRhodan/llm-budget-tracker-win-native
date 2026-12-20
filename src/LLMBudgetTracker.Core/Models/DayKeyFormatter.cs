using System.Globalization;

namespace LLMBudgetTracker.Core.Models;

/// <summary>
/// Formats and parses the yyyy-MM-dd UTC day keys that LiteLLM uses,
/// independent of the user's calendar and locale.
/// </summary>
public static class DayKeyFormatter
{
    public const string Format = "yyyy-MM-dd";

    public static string FormatUtc(DateTimeOffset date) =>
        date.UtcDateTime.ToString(Format, CultureInfo.InvariantCulture);

    public static string FormatDateOnly(DateOnly date) =>
        date.ToString(Format, CultureInfo.InvariantCulture);

    public static DateTimeOffset? ParseUtc(string value)
    {
        if (DateTime.TryParseExact(
                value,
                Format,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var dt))
        {
            return new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc));
        }

        return null;
    }

    public static DateOnly? ParseDateOnly(string value)
    {
        if (DateOnly.TryParseExact(value, Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
        {
            return d;
        }

        return null;
    }
}

public static class DailyActivityDateHelpers
{
    /// <summary>
    /// Returns the newest UTC-midnight day covering both the user's local calendar date and the UTC date.
    /// </summary>
    public static DateTimeOffset DailyActivityEndDate(DateTimeOffset now, TimeZoneInfo? localTimeZone = null)
    {
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var utcDay = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var localNow = TimeZoneInfo.ConvertTime(now, tz);
        var localDayAsUtc = new DateTimeOffset(localNow.Year, localNow.Month, localNow.Day, 0, 0, 0, TimeSpan.Zero);
        return localDayAsUtc > utcDay ? localDayAsUtc : utcDay;
    }

    /// <summary>
    /// The local calendar date of now, returned as UTC midnight of that date.
    /// </summary>
    public static DateTimeOffset LocalCalendarDay(DateTimeOffset now, TimeZoneInfo? localTimeZone = null)
    {
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var localNow = TimeZoneInfo.ConvertTime(now, tz);
        return new DateTimeOffset(localNow.Year, localNow.Month, localNow.Day, 0, 0, 0, TimeSpan.Zero);
    }

    /// <summary>
    /// Converts the calendar date of a UTC timestamp into local midnight in localTimeZone.
    /// </summary>
    public static DateTimeOffset LocalMidnightOfUtcDay(DateTimeOffset utcDay, TimeZoneInfo? localTimeZone = null)
    {
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var utcDate = utcDay.UtcDateTime.Date;
        var unspecifiedMidnight = new DateTime(utcDate.Year, utcDate.Month, utcDate.Day, 0, 0, 0, DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(unspecifiedMidnight))
        {
            unspecifiedMidnight = unspecifiedMidnight.AddHours(1);
        }

        var offset = tz.GetUtcOffset(unspecifiedMidnight);
        return new DateTimeOffset(unspecifiedMidnight, offset);
    }
}
