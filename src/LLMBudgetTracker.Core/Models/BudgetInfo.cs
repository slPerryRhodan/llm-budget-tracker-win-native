using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LLMBudgetTracker.Core.Models;

/// <summary>
/// Response from GET /v2/user/info (and normalized representation for key/team-member/team budgets).
/// </summary>
public sealed record BudgetInfo(
    string UserId,
    double Spend,
    double? MaxBudget,
    string? BudgetDuration,
    DateTimeOffset? BudgetResetAt,
    string? UserEmail,
    TemporaryBudgetIncrease? TemporaryIncrease = null)
{
    public bool HasBudgetLimit => MaxBudget is not null;

    /// <summary>
    /// Daily activity uses a rolling date window, independent of budget/reset configuration.
    /// </summary>
    public bool CanLoadDailyActivity => !string.IsNullOrEmpty(UserId);

    /// <summary>
    /// Budget left before LiteLLM rejects requests; infinite without a limit.
    /// </summary>
    public double RemainingBudget =>
        MaxBudget is null ? double.PositiveInfinity : Math.Max(MaxBudget.Value - Spend, 0);

    public string UsageText(MenuBarDisplayMode mode) => UsageText(mode, showRemaining: false);

    public string UsageText(MenuBarDisplayMode mode, bool showRemaining)
    {
        if (mode == MenuBarDisplayMode.Percentage && MaxBudget is > 0)
        {
            var share = showRemaining ? RemainingBudget / MaxBudget.Value : Spend / MaxBudget.Value;
            return $"{(share * 100).ToString("F0", CultureInfo.InvariantCulture)}%";
        }

        var value = ShowsRemaining(showRemaining) ? RemainingBudget : Spend;
        return $"${value.ToString("F2", CultureInfo.InvariantCulture)}";
    }

    /// <summary>
    /// Whether the status indicator shows remaining budget; requires a budget limit.
    /// </summary>
    public bool ShowsRemaining(bool showRemaining) => showRemaining && HasBudgetLimit;

    /// <summary>
    /// Whether the popover headline shows the remaining budget: the opposite of the status indicator.
    /// </summary>
    public bool PopoverShowsRemaining(bool menuShowsRemaining) => HasBudgetLimit && !menuShowsRemaining;

    public double FillFraction(bool showRemaining)
    {
        if (MaxBudget is not > 0)
        {
            return 0;
        }

        var used = Math.Min(1.0, Spend / MaxBudget.Value);
        return showRemaining ? Math.Min(1.0, 1.0 - used) : used;
    }

    public BudgetInfo WithUserId(string userId) => this with { UserId = userId };

    public BudgetInfo WithoutBudgetLimit() => new(
        UserId: UserId,
        Spend: Spend,
        MaxBudget: null,
        BudgetDuration: null,
        BudgetResetAt: null,
        UserEmail: UserEmail,
        TemporaryIncrease: null);

    public static string? SharedTeamBudgetText(BudgetInfo? team)
    {
        if (team?.MaxBudget is null)
        {
            return null;
        }

        return $"Shared team budget: ${team.RemainingBudget.ToString("F2", CultureInfo.InvariantCulture)} of ${team.MaxBudget.Value.ToString("F2", CultureInfo.InvariantCulture)} left. Requests stop when it runs out.";
    }
}

public sealed class BudgetInfoJsonConverter : JsonConverter<BudgetInfo>
{
    public override BudgetInfo Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Expected object for BudgetInfo.");
        }

        if (!root.TryGetProperty("user_id", out var userIdProp) || userIdProp.ValueKind != JsonValueKind.String)
        {
            throw new JsonException("Missing required string field 'user_id'.");
        }

        var userId = userIdProp.GetString() ?? throw new JsonException("Missing 'user_id'.");
        var spend = JsonLenient.TryGetDouble(root, "spend") ?? 0;
        var maxBudget = JsonLenient.TryGetDouble(root, "max_budget");
        var budgetDuration = JsonLenient.TryGetString(root, "budget_duration");
        var budgetResetAt = JsonLenient.GetOptionalDateStrict(root, "budget_reset_at");
        var userEmail = JsonLenient.TryGetString(root, "user_email");

        return new BudgetInfo(userId, spend, maxBudget, budgetDuration, budgetResetAt, userEmail);
    }

    public override void Write(Utf8JsonWriter writer, BudgetInfo value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("user_id", value.UserId);
        writer.WriteNumber("spend", value.Spend);
        if (value.MaxBudget is not null) writer.WriteNumber("max_budget", value.MaxBudget.Value);
        if (value.BudgetDuration is not null) writer.WriteString("budget_duration", value.BudgetDuration);
        if (value.BudgetResetAt is not null) writer.WriteString("budget_reset_at", value.BudgetResetAt.Value.ToString("O"));
        if (value.UserEmail is not null) writer.WriteString("user_email", value.UserEmail);
        writer.WriteEndObject();
    }
}
