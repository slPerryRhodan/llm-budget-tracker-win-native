using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LLMBudgetTracker.Core.Models;

/// <summary>
/// Shared JSON options and lenient field readers matching LiteLLM's flexible response shapes
/// and Swift's 3-step ISO8601 date decoding strategy.
/// </summary>
public static class JsonLenient
{
    public static JsonSerializerOptions ApiSerializerOptions { get; } = CreateApiOptions();

    private static JsonSerializerOptions CreateApiOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = false
        };
        options.Converters.Add(new BudgetInfoJsonConverter());
        options.Converters.Add(new KeyInfoResponseJsonConverter());
        options.Converters.Add(new KeyInfoDetailsJsonConverter());
        options.Converters.Add(new BudgetWindowJsonConverter());
        options.Converters.Add(new TeamInfoResponseJsonConverter());
        options.Converters.Add(new TeamInfoDetailsJsonConverter());
        options.Converters.Add(new TeamMemberInfoResponseJsonConverter());
        options.Converters.Add(new LiteLLMBudgetTableJsonConverter());
        options.Converters.Add(new SpendLogJsonConverter());
        options.Converters.Add(new SpendMetricsJsonConverter());
        options.Converters.Add(new ModelGroupBreakdownJsonConverter());
        options.Converters.Add(new DailyBreakdownJsonConverter());
        options.Converters.Add(new DailySpendDataJsonConverter());
        options.Converters.Add(new DailyActivityResponseJsonConverter());
        options.Converters.Add(new DailyActivityPageInfoJsonConverter());
        options.Converters.Add(new LiteLLMDateTimeOffsetConverter());
        return options;
    }

    public static string? TryGetString(JsonElement obj, string propertyName)
    {
        if (obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString();
        }

        return null;
    }

    public static double? TryGetDouble(JsonElement obj, string propertyName)
    {
        if (obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.Number &&
            prop.TryGetDouble(out var value))
        {
            return value;
        }

        return null;
    }

    public static int? TryGetInt(JsonElement obj, string propertyName)
    {
        if (obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.Number)
        {
            if (prop.TryGetInt32(out var intVal))
            {
                return intVal;
            }
        }

        return null;
    }

    public static bool? TryGetBool(JsonElement obj, string propertyName)
    {
        if (obj.TryGetProperty(propertyName, out var prop))
        {
            if (prop.ValueKind == JsonValueKind.True) return true;
            if (prop.ValueKind == JsonValueKind.False) return false;
        }

        return null;
    }

    /// <summary>
    /// Lenient date parsing: returns null if missing, null, wrong type, or unparseable.
    /// </summary>
    public static DateTimeOffset? TryGetDate(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = prop.GetString();
        return text is null ? null : TryParseLiteLLMDate(text);
    }

    /// <summary>
    /// Strict optional date parsing: returns null when absent or JSON null; throws JsonException on invalid date strings.
    /// </summary>
    public static DateTimeOffset? GetOptionalDateStrict(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            throw new JsonException($"Expected ISO8601 string for '{propertyName}'.");
        }

        var text = prop.GetString() ?? "";
        return TryParseLiteLLMDate(text)
            ?? throw new JsonException($"Cannot parse date: {text}");
    }

    /// <summary>
    /// Parses ISO8601 timestamps with fractional seconds, plain ISO8601 with timezone,
    /// or zone-less ISO8601 (interpreted as UTC).
    /// </summary>
    public static DateTimeOffset? TryParseLiteLLMDate(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        // First try standard ISO8601 with explicit timezone indicator (Z or +/-HH:MM)
        var hasExplicitZone = text.EndsWith("Z", StringComparison.OrdinalIgnoreCase) ||
                              HasTimeZoneOffset(text);

        if (hasExplicitZone)
        {
            if (DateTimeOffset.TryParse(
                    text,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var dto))
            {
                return dto.ToUniversalTime();
            }
        }

        // Zone-less LiteLLM dates are treated as UTC (e.g. "2026-05-01T00:00:00" or "2026-05-01T00:00:00.123456")
        string[] zonelessFormats =
        [
            "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF",
            "yyyy-MM-dd'T'HH:mm:ss",
            "yyyy-MM-dd HH:mm:ss.FFFFFFF",
            "yyyy-MM-dd HH:mm:ss"
        ];
        if (DateTime.TryParseExact(
                text,
                zonelessFormats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var utcDt))
        {
            return new DateTimeOffset(DateTime.SpecifyKind(utcDt, DateTimeKind.Utc));
        }

        return null;
    }

    private static bool HasTimeZoneOffset(string text)
    {
        var tIndex = text.IndexOfAny(['T', 't', ' ']);
        if (tIndex < 0) return false;
        var timePart = text[(tIndex + 1)..];
        return timePart.Contains('+') || timePart.Contains('-');
    }
}

public sealed class LiteLLMDateTimeOffsetConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.GetString() ?? "";
        return JsonLenient.TryParseLiteLLMDate(text)
            ?? throw new JsonException($"Cannot parse date: {text}");
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToUniversalTime().ToString("O"));
}
