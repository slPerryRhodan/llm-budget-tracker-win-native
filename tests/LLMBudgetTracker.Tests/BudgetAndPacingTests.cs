using System.Text.Json;
using LLMBudgetTracker.Core.Models;
using Xunit;

namespace LLMBudgetTracker.Tests;

public sealed class BudgetAndPacingTests
{
    [Theory]
    [InlineData("30s", 1)]
    [InlineData("24h", 1)]
    [InlineData("48h", 2)]
    [InlineData("1440m", 1)]
    [InlineData("30d", 30)]
    [InlineData("1w", 7)]
    [InlineData("2w", 14)]
    [InlineData("1mo", 30)]
    [InlineData("2mo", 60)]
    [InlineData("daily", 1)]
    [InlineData("weekly", 7)]
    [InlineData("monthly", 30)]
    [InlineData("unknown", 30)]
    public void BudgetDuration_ParsesKnownDurations(string raw, int expected)
    {
        Assert.Equal(expected, BudgetDuration.Days(raw));
    }

    [Theory]
    [InlineData("indefinite")]
    [InlineData("Indefinite")]
    [InlineData("none")]
    [InlineData("never")]
    public void BudgetDuration_IndefiniteReturnsNull(string raw)
    {
        Assert.Null(BudgetDuration.Days(raw));
    }

    [Fact]
    public void BudgetInfo_UsageAndRemainingCalculations()
    {
        var info = new BudgetInfo("u1", Spend: 25.0, MaxBudget: 100.0, BudgetDuration: "30d", BudgetResetAt: null, UserEmail: null);

        Assert.True(info.HasBudgetLimit);
        Assert.Equal(75.0, info.RemainingBudget, 6);
        Assert.Equal("$25.00", info.UsageText(MenuBarDisplayMode.Dollar, showRemaining: false));
        Assert.Equal("$75.00", info.UsageText(MenuBarDisplayMode.Dollar, showRemaining: true));
        Assert.Equal("25%", info.UsageText(MenuBarDisplayMode.Percentage, showRemaining: false));
        Assert.Equal("75%", info.UsageText(MenuBarDisplayMode.Percentage, showRemaining: true));
        Assert.Equal(0.25, info.FillFraction(showRemaining: false), 6);
        Assert.Equal(0.75, info.FillFraction(showRemaining: true), 6);
        Assert.True(info.PopoverShowsRemaining(menuShowsRemaining: false));
        Assert.False(info.PopoverShowsRemaining(menuShowsRemaining: true));
    }

    [Fact]
    public void BudgetInfo_WithoutLimit_NeverShowsRemaining()
    {
        var info = new BudgetInfo("u1", Spend: 12.5, MaxBudget: null, BudgetDuration: null, BudgetResetAt: null, UserEmail: null);

        Assert.False(info.HasBudgetLimit);
        Assert.True(double.IsPositiveInfinity(info.RemainingBudget));
        Assert.False(info.ShowsRemaining(true));
        Assert.False(info.PopoverShowsRemaining(false));
        Assert.Equal("$12.50", info.UsageText(MenuBarDisplayMode.Dollar, showRemaining: true));
        Assert.Equal("$12.50", info.UsageText(MenuBarDisplayMode.Percentage, showRemaining: true));
        Assert.Equal(0.0, info.FillFraction(showRemaining: true));
    }

    [Fact]
    public void SharedTeamBudgetText_FormatsWhenLimited()
    {
        var team = new BudgetInfo("", Spend: 20, MaxBudget: 100, BudgetDuration: "30d", BudgetResetAt: null, UserEmail: null);
        Assert.Equal(
            "Shared team budget: $80.00 of $100.00 left. Requests stop when it runs out.",
            BudgetInfo.SharedTeamBudgetText(team));
        Assert.Null(BudgetInfo.SharedTeamBudgetText(team.WithoutBudgetLimit()));
    }

    [Fact]
    public void PacingInfo_ComputesStatusesAcrossThresholds()
    {
        var now = new DateTimeOffset(2026, 4, 16, 12, 0, 0, TimeSpan.Zero);
        var resetAt = now.AddDays(15); // 15 passed, 15 remaining out of 30

        var under = PacingInfo.Make(new BudgetInfo("u", 40, 100, "30d", resetAt, null), now, TimeZoneInfo.Utc);
        Assert.NotNull(under);
        Assert.Equal(PacingStatus.UnderPace, under!.Status); // predicted 80 <= 85

        var onTrack = PacingInfo.Make(new BudgetInfo("u", 45, 100, "30d", resetAt, null), now, TimeZoneInfo.Utc);
        Assert.Equal(PacingStatus.OnTrack, onTrack!.Status); // predicted 90 <= 95

        var near = PacingInfo.Make(new BudgetInfo("u", 50, 100, "30d", resetAt, null), now, TimeZoneInfo.Utc);
        Assert.Equal(PacingStatus.NearLimit, near!.Status); // predicted 100 <= 105

        var over = PacingInfo.Make(new BudgetInfo("u", 60, 100, "30d", resetAt, null), now, TimeZoneInfo.Utc);
        Assert.Equal(PacingStatus.OverPace, over!.Status); // predicted 120 > 105
        Assert.True(over.IsOverBudget);
        Assert.NotNull(over.ProjectedBudgetExhaustDate(now));
    }

    [Theory]
    [InlineData("2026-05-01", 2026, 5, 1, 0, 0, 0)]
    [InlineData("2026-05-01T14:30:00Z", 2026, 5, 1, 14, 30, 0)]
    [InlineData("2026-05-01 14:30:00+02:00", 2026, 5, 1, 12, 30, 0)]
    [InlineData("2026-05-01t08:15:30.500-0400", 2026, 5, 1, 12, 15, 30)]
    public void TemporaryBudgetIncrease_ParsesPythonIsoFormats(string raw, int y, int m, int d, int hh, int mm, int ss)
    {
        var parsed = TemporaryBudgetIncrease.ParseExpiry(raw);
        Assert.NotNull(parsed);
        var utc = parsed!.Value.UtcDateTime;
        Assert.Equal(y, utc.Year);
        Assert.Equal(m, utc.Month);
        Assert.Equal(d, utc.Day);
        Assert.Equal(hh, utc.Hour);
        Assert.Equal(mm, utc.Minute);
        Assert.Equal(ss, utc.Second);
    }

    [Fact]
    public void TemporaryBudgetIncrease_AppliesOnlyWhileFutureAndWithBaseLimit()
    {
        var now = new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);
        const string json = """
        {
          "info": {
            "user_id": "u1",
            "spend": 10.0,
            "max_budget": 50.0,
            "budget_duration": "30d",
            "metadata": {
              "temp_budget_increase": 25.0,
              "temp_budget_expiry": "2026-05-02T00:00:00Z"
            }
          }
        }
        """;

        var decoded = JsonSerializer.Deserialize<KeyInfoResponse>(json, JsonLenient.ApiSerializerOptions);
        var activeBudget = decoded!.Info!.ToBudgetInfo(now);
        Assert.Equal(75.0, activeBudget.MaxBudget);
        Assert.NotNull(activeBudget.TemporaryIncrease);

        var expiredBudget = decoded.Info.ToBudgetInfo(now.AddDays(5));
        Assert.Equal(50.0, expiredBudget.MaxBudget);
        Assert.Null(expiredBudget.TemporaryIncrease);
    }
}
