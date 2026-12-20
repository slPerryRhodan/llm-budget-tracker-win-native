using System.Text.Json;
using System.Text.Json.Serialization;

namespace LLMBudgetTracker.Core.Models;

public sealed record TeamMemberInfoResponse(
    string UserId,
    double Spend,
    string? UserEmail,
    LiteLLMBudgetTable? LiteLLMBudgetTable)
{
    public BudgetInfo ToBudgetInfo(DateTimeOffset now)
    {
        var increase = LiteLLMBudgetTable?.TemporaryIncrease?.Active(now);
        var maxBudget = LiteLLMBudgetTable?.MaxBudget is not null
            ? LiteLLMBudgetTable.MaxBudget.Value + (increase?.Amount ?? 0)
            : (double?)null;

        return new BudgetInfo(
            UserId: UserId,
            Spend: Spend,
            MaxBudget: maxBudget,
            BudgetDuration: LiteLLMBudgetTable?.BudgetDuration,
            BudgetResetAt: LiteLLMBudgetTable?.BudgetResetAt,
            UserEmail: UserEmail,
            TemporaryIncrease: increase);
    }
}

public sealed record LiteLLMBudgetTable(
    double? MaxBudget,
    string? BudgetDuration,
    DateTimeOffset? BudgetResetAt,
    TemporaryBudgetIncrease? TemporaryIncrease);

public sealed class TeamMemberInfoResponseJsonConverter : JsonConverter<TeamMemberInfoResponse>
{
    public override TeamMemberInfoResponse Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Expected object for TeamMemberInfoResponse.");
        }

        var userId = JsonLenient.TryGetString(root, "user_id") ?? "";
        var spend = JsonLenient.TryGetDouble(root, "spend") ?? 0;
        var userEmail = JsonLenient.TryGetString(root, "user_email");

        LiteLLMBudgetTable? budgetTable = null;
        if (root.TryGetProperty("litellm_budget_table", out var tableProp) &&
            tableProp.ValueKind != JsonValueKind.Null)
        {
            budgetTable = tableProp.Deserialize<LiteLLMBudgetTable>(options);
        }

        return new TeamMemberInfoResponse(userId, spend, userEmail, budgetTable);
    }

    public override void Write(Utf8JsonWriter writer, TeamMemberInfoResponse value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("user_id", value.UserId);
        writer.WriteNumber("spend", value.Spend);
        if (value.UserEmail is not null) writer.WriteString("user_email", value.UserEmail);
        if (value.LiteLLMBudgetTable is not null)
        {
            writer.WritePropertyName("litellm_budget_table");
            JsonSerializer.Serialize(writer, value.LiteLLMBudgetTable, options);
        }

        writer.WriteEndObject();
    }
}

public sealed class LiteLLMBudgetTableJsonConverter : JsonConverter<LiteLLMBudgetTable>
{
    public override LiteLLMBudgetTable Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Expected object for LiteLLMBudgetTable.");
        }

        var maxBudget = JsonLenient.TryGetDouble(root, "max_budget");
        var budgetDuration = JsonLenient.TryGetString(root, "budget_duration");
        var budgetResetAt = JsonLenient.TryGetDate(root, "budget_reset_at");
        var tempIncrease = TemporaryBudgetIncrease.DecodeFromElement(root);

        return new LiteLLMBudgetTable(maxBudget, budgetDuration, budgetResetAt, tempIncrease);
    }

    public override void Write(Utf8JsonWriter writer, LiteLLMBudgetTable value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        if (value.MaxBudget is not null) writer.WriteNumber("max_budget", value.MaxBudget.Value);
        if (value.BudgetDuration is not null) writer.WriteString("budget_duration", value.BudgetDuration);
        if (value.BudgetResetAt is not null) writer.WriteString("budget_reset_at", value.BudgetResetAt.Value.ToString("O"));
        writer.WriteEndObject();
    }
}
