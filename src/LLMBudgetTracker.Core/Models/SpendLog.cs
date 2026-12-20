using System.Text.Json;
using System.Text.Json.Serialization;

namespace LLMBudgetTracker.Core.Models;

public sealed record SpendLog(
    string RequestId,
    double Spend,
    DateTimeOffset StartTime,
    string? Model = null,
    int? PromptTokens = null,
    int? CompletionTokens = null)
{
    public string Id => RequestId;

    public static SpendLog Create(
        double spend,
        DateTimeOffset startTime,
        string? requestId = null,
        string? model = null,
        int? promptTokens = null,
        int? completionTokens = null) =>
        new(requestId ?? Guid.NewGuid().ToString(), spend, startTime, model, promptTokens, completionTokens);
}

public sealed record SpendMetrics(
    double Spend = 0,
    int PromptTokens = 0,
    int CompletionTokens = 0,
    int CacheReadInputTokens = 0,
    int CacheCreationInputTokens = 0,
    int TotalTokens = 0,
    int SuccessfulRequests = 0,
    int FailedRequests = 0,
    int ApiRequests = 0)
{
    public static SpendMetrics operator +(SpendMetrics lhs, SpendMetrics rhs) => new(
        Spend: lhs.Spend + rhs.Spend,
        PromptTokens: lhs.PromptTokens + rhs.PromptTokens,
        CompletionTokens: lhs.CompletionTokens + rhs.CompletionTokens,
        CacheReadInputTokens: lhs.CacheReadInputTokens + rhs.CacheReadInputTokens,
        CacheCreationInputTokens: lhs.CacheCreationInputTokens + rhs.CacheCreationInputTokens,
        TotalTokens: lhs.TotalTokens + rhs.TotalTokens,
        SuccessfulRequests: lhs.SuccessfulRequests + rhs.SuccessfulRequests,
        FailedRequests: lhs.FailedRequests + rhs.FailedRequests,
        ApiRequests: lhs.ApiRequests + rhs.ApiRequests);
}

public sealed record ModelGroupBreakdown(SpendMetrics Metrics);

public sealed record DailyBreakdown(
    IReadOnlyDictionary<string, ModelGroupBreakdown> ModelGroups,
    IReadOnlyDictionary<string, ModelGroupBreakdown>? Models = null)
{
    public IReadOnlyDictionary<string, ModelGroupBreakdown> ModelsMap { get; } =
        Models ?? new Dictionary<string, ModelGroupBreakdown>();

    /// <summary>
    /// Per-model breakdown to display. Models and ModelGroups are alternate views of the same spend,
    /// so prefer complete Models and never sum both.
    /// </summary>
    public IReadOnlyDictionary<string, ModelGroupBreakdown> PerModel =>
        ModelsMap.Count == 0 ? ModelGroups : ModelsMap;
}

public sealed record DailySpendData(
    string Date,
    SpendMetrics Metrics,
    DailyBreakdown? Breakdown = null)
{
    public SpendLog? ToSpendLog()
    {
        var parsedDate = DayKeyFormatter.ParseUtc(Date);
        if (parsedDate is null)
        {
            return null;
        }

        return SpendLog.Create(
            spend: Metrics.Spend,
            startTime: parsedDate.Value,
            promptTokens: Metrics.PromptTokens,
            completionTokens: Metrics.CompletionTokens);
    }

    public static IReadOnlyList<DailySpendData> CombinedByDate(IEnumerable<DailySpendData> entries)
    {
        var order = new List<string>();
        var byDate = new Dictionary<string, DailySpendData>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (byDate.TryGetValue(entry.Date, out var existing))
            {
                byDate[entry.Date] = existing.Adding(entry);
            }
            else
            {
                order.Add(entry.Date);
                byDate[entry.Date] = entry;
            }
        }

        var result = new List<DailySpendData>(order.Count);
        foreach (var key in order)
        {
            result.Add(byDate[key]);
        }

        return result;
    }

    private DailySpendData Adding(DailySpendData other)
    {
        DailyBreakdown? combined;
        if (Breakdown is not null && other.Breakdown is not null)
        {
            combined = new DailyBreakdown(
                ModelGroups: MergeMaps(Breakdown.ModelGroups, other.Breakdown.ModelGroups),
                Models: MergeMaps(Breakdown.ModelsMap, other.Breakdown.ModelsMap));
        }
        else
        {
            combined = Breakdown ?? other.Breakdown;
        }

        return new DailySpendData(Date, Metrics + other.Metrics, combined);
    }

    private static Dictionary<string, ModelGroupBreakdown> MergeMaps(
        IReadOnlyDictionary<string, ModelGroupBreakdown> lhs,
        IReadOnlyDictionary<string, ModelGroupBreakdown> rhs)
    {
        var merged = new Dictionary<string, ModelGroupBreakdown>(lhs, StringComparer.Ordinal);
        foreach (var (k, v) in rhs)
        {
            if (merged.TryGetValue(k, out var existing))
            {
                merged[k] = new ModelGroupBreakdown(existing.Metrics + v.Metrics);
            }
            else
            {
                merged[k] = v;
            }
        }

        return merged;
    }
}

public sealed record DailyActivityResponse(
    IReadOnlyList<DailySpendData> Results,
    DailyActivityPageInfo? Metadata)
{
    public bool HasMore => Metadata?.HasMore ?? false;
}

public sealed record DailyActivityPageInfo(bool HasMore);

public sealed record CachedActivityEnvelope
{
    public const int CurrentVersion = 4;

    [JsonPropertyName("version")]
    public int Version { get; init; } = CurrentVersion;

    [JsonPropertyName("userId")]
    public string? UserId { get; init; }

    [JsonPropertyName("items")]
    public IReadOnlyList<DailySpendData> Items { get; init; } = [];

    [JsonConstructor]
    public CachedActivityEnvelope(int version, string? userId, IReadOnlyList<DailySpendData> items)
    {
        Version = version;
        UserId = userId;
        Items = items ?? [];
    }

    public CachedActivityEnvelope(string? userId, IReadOnlyList<DailySpendData> items)
        : this(CurrentVersion, userId, items)
    {
    }

    public IReadOnlyList<DailySpendData>? ItemsForUser(string? userId)
    {
        if (Version != CurrentVersion)
        {
            return null;
        }

        if (userId is not null && !string.Equals(UserId, userId, StringComparison.Ordinal))
        {
            return null;
        }

        return Items;
    }
}

public sealed class SpendLogJsonConverter : JsonConverter<SpendLog>
{
    public override SpendLog Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        var requestId = JsonLenient.TryGetString(root, "request_id") ?? Guid.NewGuid().ToString();
        var spend = JsonLenient.TryGetDouble(root, "spend") ?? 0;
        var startTime = JsonLenient.TryGetDate(root, "startTime") ?? DateTimeOffset.UtcNow;
        var model = JsonLenient.TryGetString(root, "model");
        var promptTokens = JsonLenient.TryGetInt(root, "prompt_tokens");
        var completionTokens = JsonLenient.TryGetInt(root, "completion_tokens");
        return new SpendLog(requestId, spend, startTime, model, promptTokens, completionTokens);
    }

    public override void Write(Utf8JsonWriter writer, SpendLog value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("request_id", value.RequestId);
        writer.WriteNumber("spend", value.Spend);
        writer.WriteString("startTime", value.StartTime.ToString("O"));
        if (value.Model is not null) writer.WriteString("model", value.Model);
        if (value.PromptTokens is not null) writer.WriteNumber("prompt_tokens", value.PromptTokens.Value);
        if (value.CompletionTokens is not null) writer.WriteNumber("completion_tokens", value.CompletionTokens.Value);
        writer.WriteEndObject();
    }
}

public sealed class SpendMetricsJsonConverter : JsonConverter<SpendMetrics>
{
    public override SpendMetrics Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return new SpendMetrics();

        return new SpendMetrics(
            Spend: JsonLenient.TryGetDouble(root, "spend") ?? 0,
            PromptTokens: JsonLenient.TryGetInt(root, "prompt_tokens") ?? 0,
            CompletionTokens: JsonLenient.TryGetInt(root, "completion_tokens") ?? 0,
            CacheReadInputTokens: JsonLenient.TryGetInt(root, "cache_read_input_tokens") ?? 0,
            CacheCreationInputTokens: JsonLenient.TryGetInt(root, "cache_creation_input_tokens") ?? 0,
            TotalTokens: JsonLenient.TryGetInt(root, "total_tokens") ?? 0,
            SuccessfulRequests: JsonLenient.TryGetInt(root, "successful_requests") ?? 0,
            FailedRequests: JsonLenient.TryGetInt(root, "failed_requests") ?? 0,
            ApiRequests: JsonLenient.TryGetInt(root, "api_requests") ?? 0);
    }

    public override void Write(Utf8JsonWriter writer, SpendMetrics value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteNumber("spend", value.Spend);
        writer.WriteNumber("prompt_tokens", value.PromptTokens);
        writer.WriteNumber("completion_tokens", value.CompletionTokens);
        writer.WriteNumber("cache_read_input_tokens", value.CacheReadInputTokens);
        writer.WriteNumber("cache_creation_input_tokens", value.CacheCreationInputTokens);
        writer.WriteNumber("total_tokens", value.TotalTokens);
        writer.WriteNumber("successful_requests", value.SuccessfulRequests);
        writer.WriteNumber("failed_requests", value.FailedRequests);
        writer.WriteNumber("api_requests", value.ApiRequests);
        writer.WriteEndObject();
    }
}

public sealed class ModelGroupBreakdownJsonConverter : JsonConverter<ModelGroupBreakdown>
{
    public override ModelGroupBreakdown Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        SpendMetrics metrics = new();
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("metrics", out var metricsProp) &&
            metricsProp.ValueKind == JsonValueKind.Object)
        {
            metrics = metricsProp.Deserialize<SpendMetrics>(options) ?? new SpendMetrics();
        }

        return new ModelGroupBreakdown(metrics);
    }

    public override void Write(Utf8JsonWriter writer, ModelGroupBreakdown value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("metrics");
        JsonSerializer.Serialize(writer, value.Metrics, options);
        writer.WriteEndObject();
    }
}

public sealed class DailyBreakdownJsonConverter : JsonConverter<DailyBreakdown>
{
    public override DailyBreakdown Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        var modelGroups = ReadMap(root, "model_groups", options);
        var models = ReadMap(root, "models", options);
        return new DailyBreakdown(modelGroups, models);
    }

    private static Dictionary<string, ModelGroupBreakdown> ReadMap(
        JsonElement root,
        string propName,
        JsonSerializerOptions options)
    {
        var map = new Dictionary<string, ModelGroupBreakdown>(StringComparer.Ordinal);
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty(propName, out var prop) &&
            prop.ValueKind == JsonValueKind.Object)
        {
            foreach (var entry in prop.EnumerateObject())
            {
                if (entry.Value.ValueKind == JsonValueKind.Object)
                {
                    var breakdown = entry.Value.Deserialize<ModelGroupBreakdown>(options);
                    if (breakdown is not null)
                    {
                        map[entry.Name] = breakdown;
                    }
                }
            }
        }

        return map;
    }

    public override void Write(Utf8JsonWriter writer, DailyBreakdown value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("model_groups");
        JsonSerializer.Serialize(writer, value.ModelGroups, options);
        writer.WritePropertyName("models");
        JsonSerializer.Serialize(writer, value.ModelsMap, options);
        writer.WriteEndObject();
    }
}

public sealed class DailySpendDataJsonConverter : JsonConverter<DailySpendData>
{
    public override DailySpendData Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        var date = JsonLenient.TryGetString(root, "date") ?? "";
        SpendMetrics metrics = new();
        if (root.TryGetProperty("metrics", out var metricsProp) && metricsProp.ValueKind == JsonValueKind.Object)
        {
            metrics = metricsProp.Deserialize<SpendMetrics>(options) ?? new SpendMetrics();
        }

        DailyBreakdown? breakdown = null;
        if (root.TryGetProperty("breakdown", out var breakdownProp) && breakdownProp.ValueKind == JsonValueKind.Object)
        {
            try
            {
                breakdown = breakdownProp.Deserialize<DailyBreakdown>(options);
            }
            catch
            {
                breakdown = null;
            }
        }

        return new DailySpendData(date, metrics, breakdown);
    }

    public override void Write(Utf8JsonWriter writer, DailySpendData value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("date", value.Date);
        writer.WritePropertyName("metrics");
        JsonSerializer.Serialize(writer, value.Metrics, options);
        if (value.Breakdown is not null)
        {
            writer.WritePropertyName("breakdown");
            JsonSerializer.Serialize(writer, value.Breakdown, options);
        }

        writer.WriteEndObject();
    }
}

public sealed class DailyActivityResponseJsonConverter : JsonConverter<DailyActivityResponse>
{
    public override DailyActivityResponse Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("results", out var resultsProp) ||
            resultsProp.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("Missing 'results' array in DailyActivityResponse.");
        }

        var results = resultsProp.Deserialize<List<DailySpendData>>(options) ?? [];
        DailyActivityPageInfo? metadata = null;
        if (root.TryGetProperty("metadata", out var metaProp) && metaProp.ValueKind == JsonValueKind.Object)
        {
            try
            {
                metadata = metaProp.Deserialize<DailyActivityPageInfo>(options);
            }
            catch
            {
                metadata = null;
            }
        }

        return new DailyActivityResponse(results, metadata);
    }

    public override void Write(Utf8JsonWriter writer, DailyActivityResponse value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("results");
        JsonSerializer.Serialize(writer, value.Results, options);
        if (value.Metadata is not null)
        {
            writer.WritePropertyName("metadata");
            JsonSerializer.Serialize(writer, value.Metadata, options);
        }

        writer.WriteEndObject();
    }
}

public sealed class DailyActivityPageInfoJsonConverter : JsonConverter<DailyActivityPageInfo>
{
    public override DailyActivityPageInfo Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var hasMore = JsonLenient.TryGetBool(doc.RootElement, "has_more") ?? false;
        return new DailyActivityPageInfo(hasMore);
    }

    public override void Write(Utf8JsonWriter writer, DailyActivityPageInfo value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteBoolean("has_more", value.HasMore);
        writer.WriteEndObject();
    }
}
