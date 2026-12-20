using System.Text.Json;
using System.Text.Json.Serialization;

namespace LLMBudgetTracker.Core.Models;

public sealed record KeyInfoResponse(KeyInfoDetails? Info);

public sealed record KeyInfoDetails(
    string? TeamId,
    string? UserId,
    double? Spend,
    double? MaxBudget,
    string? BudgetDuration,
    DateTimeOffset? BudgetResetAt,
    IReadOnlyList<BudgetWindow>? BudgetLimits,
    IReadOnlyDictionary<string, BudgetWindowUsage>? BudgetLimitsUsage,
    TemporaryBudgetIncrease? TemporaryIncrease)
{
    public IReadOnlyList<BudgetInfo> WindowBudgets()
    {
        if (BudgetLimits is null || BudgetLimits.Count == 0 || BudgetLimitsUsage is null)
        {
            return [];
        }

        var result = new List<BudgetInfo>();
        foreach (var window in BudgetLimits)
        {
            if (BudgetLimitsUsage.TryGetValue(window.BudgetDuration, out var usage) &&
                usage.CurrentSpend is not null)
            {
                result.Add(new BudgetInfo(
                    UserId: UserId ?? "",
                    Spend: usage.CurrentSpend.Value,
                    MaxBudget: window.MaxBudget,
                    BudgetDuration: window.BudgetDuration,
                    BudgetResetAt: window.ResetAt,
                    UserEmail: null));
            }
        }

        return result;
    }

    public BudgetInfo ToBudgetInfo(DateTimeOffset now)
    {
        var increase = MaxBudget is null ? null : TemporaryIncrease?.Active(now);
        return new BudgetInfo(
            UserId: UserId ?? "",
            Spend: Spend ?? 0,
            MaxBudget: MaxBudget is not null ? MaxBudget.Value + (increase?.Amount ?? 0) : null,
            BudgetDuration: BudgetDuration,
            BudgetResetAt: BudgetResetAt,
            UserEmail: null,
            TemporaryIncrease: increase);
    }
}

public sealed record BudgetWindow(
    string BudgetDuration,
    double MaxBudget,
    DateTimeOffset? ResetAt);

public sealed record BudgetWindowUsage(double? CurrentSpend);

public sealed class KeyInfoResponseJsonConverter : JsonConverter<KeyInfoResponse>
{
    public override KeyInfoResponse Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Expected object for KeyInfoResponse.");
        }

        KeyInfoDetails? info = null;
        if (root.TryGetProperty("info", out var infoProp) && infoProp.ValueKind != JsonValueKind.Null)
        {
            info = infoProp.Deserialize<KeyInfoDetails>(options);
        }

        return new KeyInfoResponse(info);
    }

    public override void Write(Utf8JsonWriter writer, KeyInfoResponse value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("info");
        JsonSerializer.Serialize(writer, value.Info, options);
        writer.WriteEndObject();
    }
}

public sealed class KeyInfoDetailsJsonConverter : JsonConverter<KeyInfoDetails>
{
    public override KeyInfoDetails Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Expected object for KeyInfoDetails.");
        }

        string? teamId = null;
        if (root.TryGetProperty("team_id", out var teamProp) && teamProp.ValueKind != JsonValueKind.Null)
        {
            teamId = teamProp.ValueKind == JsonValueKind.String
                ? teamProp.GetString()
                : throw new JsonException("Expected string for 'team_id'.");
        }

        var userId = JsonLenient.TryGetString(root, "user_id");
        var spend = JsonLenient.TryGetDouble(root, "spend");
        var maxBudget = JsonLenient.TryGetDouble(root, "max_budget");
        var budgetDuration = JsonLenient.TryGetString(root, "budget_duration");
        var budgetResetAt = JsonLenient.TryGetDate(root, "budget_reset_at");

        IReadOnlyList<BudgetWindow>? budgetLimits = null;
        if (root.TryGetProperty("budget_limits", out var limitsProp))
        {
            if (limitsProp.ValueKind == JsonValueKind.Array)
            {
                try
                {
                    budgetLimits = limitsProp.Deserialize<List<BudgetWindow>>(options);
                }
                catch
                {
                    budgetLimits = null;
                }
            }
            else if (limitsProp.ValueKind == JsonValueKind.String)
            {
                var raw = limitsProp.GetString();
                if (!string.IsNullOrEmpty(raw))
                {
                    try
                    {
                        budgetLimits = JsonSerializer.Deserialize<List<BudgetWindow>>(raw, options);
                    }
                    catch
                    {
                        budgetLimits = null;
                    }
                }
            }
        }

        IReadOnlyDictionary<string, BudgetWindowUsage>? budgetLimitsUsage = null;
        if (root.TryGetProperty("budget_limits_usage", out var usageProp) &&
            usageProp.ValueKind == JsonValueKind.Object)
        {
            var map = new Dictionary<string, BudgetWindowUsage>();
            foreach (var prop in usageProp.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.Object)
                {
                    map[prop.Name] = new BudgetWindowUsage(JsonLenient.TryGetDouble(prop.Value, "current_spend"));
                }
            }

            budgetLimitsUsage = map;
        }

        TemporaryBudgetIncrease? tempIncrease = null;
        if (root.TryGetProperty("metadata", out var metadataProp) &&
            metadataProp.ValueKind == JsonValueKind.Object)
        {
            tempIncrease = TemporaryBudgetIncrease.DecodeFromElement(metadataProp);
        }

        return new KeyInfoDetails(
            teamId,
            userId,
            spend,
            maxBudget,
            budgetDuration,
            budgetResetAt,
            budgetLimits,
            budgetLimitsUsage,
            tempIncrease);
    }

    public override void Write(Utf8JsonWriter writer, KeyInfoDetails value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        if (value.TeamId is not null) writer.WriteString("team_id", value.TeamId);
        if (value.UserId is not null) writer.WriteString("user_id", value.UserId);
        if (value.Spend is not null) writer.WriteNumber("spend", value.Spend.Value);
        if (value.MaxBudget is not null) writer.WriteNumber("max_budget", value.MaxBudget.Value);
        if (value.BudgetDuration is not null) writer.WriteString("budget_duration", value.BudgetDuration);
        if (value.BudgetResetAt is not null) writer.WriteString("budget_reset_at", value.BudgetResetAt.Value.ToString("O"));
        writer.WriteEndObject();
    }
}

public sealed class BudgetWindowJsonConverter : JsonConverter<BudgetWindow>
{
    public override BudgetWindow Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Expected object for BudgetWindow.");
        }

        var duration = JsonLenient.TryGetString(root, "budget_duration")
            ?? throw new JsonException("Missing 'budget_duration'.");
        var maxBudget = JsonLenient.TryGetDouble(root, "max_budget")
            ?? throw new JsonException("Missing 'max_budget'.");
        var resetAt = JsonLenient.TryGetDate(root, "reset_at");

        return new BudgetWindow(duration, maxBudget, resetAt);
    }

    public override void Write(Utf8JsonWriter writer, BudgetWindow value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("budget_duration", value.BudgetDuration);
        writer.WriteNumber("max_budget", value.MaxBudget);
        if (value.ResetAt is not null) writer.WriteString("reset_at", value.ResetAt.Value.ToString("O"));
        writer.WriteEndObject();
    }
}
