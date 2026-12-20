using System.Text.Json;
using System.Text.Json.Serialization;

namespace LLMBudgetTracker.Core.Models;

public sealed record TeamInfoResponse(TeamInfoDetails TeamInfo);

public sealed record TeamInfoDetails(
    double? Spend,
    double? MaxBudget,
    string? BudgetDuration,
    DateTimeOffset? BudgetResetAt,
    LiteLLMBudgetTable? TeamMemberBudgetTable)
{
    public BudgetInfo ToBudgetInfo() => new(
        UserId: "",
        Spend: Spend ?? 0,
        MaxBudget: MaxBudget,
        BudgetDuration: BudgetDuration,
        BudgetResetAt: BudgetResetAt,
        UserEmail: null);
}

public sealed class TeamInfoResponseJsonConverter : JsonConverter<TeamInfoResponse>
{
    public override TeamInfoResponse Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("team_info", out var teamProp) ||
            teamProp.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Missing 'team_info'.");
        }

        var details = teamProp.Deserialize<TeamInfoDetails>(options)
            ?? throw new JsonException("Invalid 'team_info'.");
        return new TeamInfoResponse(details);
    }

    public override void Write(Utf8JsonWriter writer, TeamInfoResponse value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("team_info");
        JsonSerializer.Serialize(writer, value.TeamInfo, options);
        writer.WriteEndObject();
    }
}

public sealed class TeamInfoDetailsJsonConverter : JsonConverter<TeamInfoDetails>
{
    public override TeamInfoDetails Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Expected object for TeamInfoDetails.");
        }

        var spend = JsonLenient.TryGetDouble(root, "spend");
        var maxBudget = JsonLenient.TryGetDouble(root, "max_budget");
        var budgetDuration = JsonLenient.TryGetString(root, "budget_duration");
        var budgetResetAt = JsonLenient.TryGetDate(root, "budget_reset_at");

        LiteLLMBudgetTable? memberTable = null;
        if (root.TryGetProperty("team_member_budget_table", out var tableProp) &&
            tableProp.ValueKind == JsonValueKind.Object)
        {
            try
            {
                memberTable = tableProp.Deserialize<LiteLLMBudgetTable>(options);
            }
            catch
            {
                memberTable = null;
            }
        }

        return new TeamInfoDetails(spend, maxBudget, budgetDuration, budgetResetAt, memberTable);
    }

    public override void Write(Utf8JsonWriter writer, TeamInfoDetails value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        if (value.Spend is not null) writer.WriteNumber("spend", value.Spend.Value);
        if (value.MaxBudget is not null) writer.WriteNumber("max_budget", value.MaxBudget.Value);
        if (value.BudgetDuration is not null) writer.WriteString("budget_duration", value.BudgetDuration);
        if (value.BudgetResetAt is not null) writer.WriteString("budget_reset_at", value.BudgetResetAt.Value.ToString("O"));
        writer.WriteEndObject();
    }
}
