using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LLMBudgetTracker.Core.Models;

/// <summary>
/// A LiteLLM temporary budget increase: temp_budget_increase (USD) until temp_budget_expiry.
/// LiteLLM enforces max_budget + amount while the expiry lies in the future.
/// </summary>
public sealed record TemporaryBudgetIncrease(double Amount, DateTimeOffset ExpiresAt)
{
    public const string IncreaseJsonKey = "temp_budget_increase";
    public const string ExpiryJsonKey = "temp_budget_expiry";

    public double ActiveAmount(DateTimeOffset now) =>
        Amount > 0 && ExpiresAt > now ? Amount : 0;

    public TemporaryBudgetIncrease? Active(DateTimeOffset now) =>
        ActiveAmount(now) > 0 ? this : null;

    public string IncludedText =>
        $"Includes temporary +${Amount.ToString("F2", CultureInfo.InvariantCulture)} until {LocalExpiryText}";

    public string TooltipText =>
        $"Temporary increase: +${Amount.ToString("F2", CultureInfo.InvariantCulture)} until {LocalExpiryText}";

    private string LocalExpiryText =>
        ExpiresAt.ToLocalTime().ToString("MMM d, yyyy, h:mm tt", CultureInfo.CurrentCulture);

    public static TemporaryBudgetIncrease? Make(double? increase, string? expiry)
    {
        if (increase is null || !double.IsFinite(increase.Value) || increase.Value <= 0 || expiry is null)
        {
            return null;
        }

        var expiresAt = ParseExpiry(expiry);
        return expiresAt is null ? null : new TemporaryBudgetIncrease(increase.Value, expiresAt.Value);
    }

    public static TemporaryBudgetIncrease? DecodeFromElement(JsonElement? element)
    {
        if (element is null || element.Value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var obj = element.Value;
        double? increase = null;
        if (obj.TryGetProperty(IncreaseJsonKey, out var incProp) && incProp.ValueKind == JsonValueKind.Number &&
            incProp.TryGetDouble(out var incVal))
        {
            increase = incVal;
        }

        string? expiry = null;
        if (obj.TryGetProperty(ExpiryJsonKey, out var expProp) && expProp.ValueKind == JsonValueKind.String)
        {
            expiry = expProp.GetString();
        }

        return Make(increase, expiry);
    }

    /// <summary>
    /// Parses YYYY-MM-DD or YYYY-MM-DD hh[:mm[:ss[.fraction]]][Z|±hh[:mm]] with T, t, or space
    /// between date and time, matching Python's datetime.fromisoformat in LiteLLM. No zone means UTC.
    /// </summary>
    public static DateTimeOffset? ParseExpiry(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length < 10)
        {
            return null;
        }

        var year = ReadNumber(bytes, 0, 4);
        var month = ReadNumber(bytes, 5, 2);
        var day = ReadNumber(bytes, 8, 2);
        if (year is null || bytes[4] != (byte)'-' || month is null || bytes[7] != (byte)'-' || day is null)
        {
            return null;
        }

        var time = bytes.Length > 10
            ? ParseTime(bytes)
            : new ParsedTime(0, 0, 0, 0, 0);

        if (time is null ||
            month.Value is < 1 or > 12 ||
            day.Value is < 1 or > 31 ||
            time.Value.Hour is < 0 or > 23 ||
            time.Value.Minute is < 0 or > 59 ||
            time.Value.Second is < 0 or > 59)
        {
            return null;
        }

        if (day.Value > DateTime.DaysInMonth(year.Value, month.Value))
        {
            return null;
        }

        var baseUtc = new DateTimeOffset(
            year.Value,
            month.Value,
            day.Value,
            time.Value.Hour,
            time.Value.Minute,
            time.Value.Second,
            TimeSpan.Zero);

        var deltaSeconds = time.Value.Fraction - time.Value.OffsetSeconds;
        return baseUtc.AddSeconds(deltaSeconds);
    }

    private readonly record struct ParsedTime(int Hour, int Minute, int Second, double Fraction, int OffsetSeconds);

    private static ParsedTime? ParseTime(byte[] bytes)
    {
        var sep = bytes[10];
        if (sep != (byte)'T' && sep != (byte)'t' && sep != (byte)' ')
        {
            return null;
        }

        var hour = ReadNumber(bytes, 11, 2);
        if (hour is null)
        {
            return null;
        }

        var index = 13;
        var minute = 0;
        var second = 0;
        var hasSeconds = false;

        var minVal = ReadColonNumber(bytes, index);
        if (minVal is not null)
        {
            minute = minVal.Value;
            index += 3;
            var secVal = ReadColonNumber(bytes, index);
            if (secVal is not null)
            {
                second = secVal.Value;
                hasSeconds = true;
                index += 3;
            }
        }

        var fraction = 0.0;
        if (hasSeconds && index < bytes.Length && bytes[index] == (byte)'.')
        {
            var start = index + 1;
            index = start;
            var scale = 0.1;
            while (index < bytes.Length && IsDigit(bytes[index]))
            {
                fraction += (bytes[index] - (byte)'0') * scale;
                scale /= 10.0;
                index++;
            }

            if (index == start)
            {
                return null;
            }
        }

        var offsetSeconds = 0;
        if (index < bytes.Length)
        {
            if (bytes[index] == (byte)'Z')
            {
                index++;
            }
            else
            {
                var offset = ParseOffset(bytes, index);
                if (offset is null)
                {
                    return null;
                }

                offsetSeconds = offset.Value.Seconds;
                index += offset.Value.Length;
            }
        }

        if (index != bytes.Length)
        {
            return null;
        }

        return new ParsedTime(hour.Value, minute, second, fraction, offsetSeconds);
    }

    private static int? ReadColonNumber(byte[] bytes, int index)
    {
        if (index >= bytes.Length || bytes[index] != (byte)':')
        {
            return null;
        }

        return ReadNumber(bytes, index + 1, 2);
    }

    private static (int Seconds, int Length)? ParseOffset(byte[] bytes, int index)
    {
        var sign = bytes[index];
        if (sign != (byte)'+' && sign != (byte)'-')
        {
            return null;
        }

        var hours = ReadNumber(bytes, index + 1, 2);
        if (hours is null)
        {
            return null;
        }

        var minutes = 0;
        var length = 3;

        var colonMin = ReadColonNumber(bytes, index + 3);
        if (colonMin is not null)
        {
            minutes = colonMin.Value;
            length = 6;
        }
        else
        {
            var compactMin = ReadNumber(bytes, index + 3, 2);
            if (compactMin is not null)
            {
                minutes = compactMin.Value;
                length = 5;
            }
        }

        if (hours.Value is < 0 or > 23 || minutes is < 0 or > 59)
        {
            return null;
        }

        var seconds = hours.Value * 3_600 + minutes * 60;
        return (sign == (byte)'-' ? -seconds : seconds, length);
    }

    private static int? ReadNumber(byte[] bytes, int start, int length)
    {
        if (start + length > bytes.Length)
        {
            return null;
        }

        var value = 0;
        for (var i = start; i < start + length; i++)
        {
            if (!IsDigit(bytes[i]))
            {
                return null;
            }

            value = value * 10 + (bytes[i] - (byte)'0');
        }

        return value;
    }

    private static bool IsDigit(byte b) => b is >= (byte)'0' and <= (byte)'9';
}
