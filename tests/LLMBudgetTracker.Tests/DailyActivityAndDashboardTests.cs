using System.Net;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;
using Xunit;

namespace LLMBudgetTracker.Tests;

public sealed class DailyActivityAndDashboardTests
{
    [Fact]
    public void DailyActivityCache_SaveLoadMergeAndUserIsolation()
    {
        var store = new InMemoryEncryptedStore();
        var day1 = new DailySpendData("2026-04-10", new SpendMetrics(Spend: 5.0));
        DailyActivityCache.Save(store, [day1], userId: "user-a");

        var loadedA = DailyActivityCache.Load(store, userId: "user-a");
        Assert.Single(loadedA);
        Assert.Equal(5.0, loadedA[0].Metrics.Spend);

        // Loading for a different user discards cache
        var loadedB = DailyActivityCache.Load(store, userId: "user-b");
        Assert.Empty(loadedB);
        Assert.False(store.ContainsKey(StorageKeys.App.DailyActivityCache));
    }

    [Fact]
    public void DailyActivityCache_MergeBackfillsZeroDaysAndPrunesRetention()
    {
        var today = new DateTimeOffset(2026, 4, 20, 0, 0, 0, TimeSpan.Zero);
        var start = today.AddDays(-2);
        var oldEntry = new DailySpendData("2026-01-01", new SpendMetrics(Spend: 99));
        var fetched = new DailySpendData("2026-04-20", new SpendMetrics(Spend: 3.5));

        var merged = DailyActivityCache.Merge([oldEntry], [fetched], start, today);

        Assert.DoesNotContain(merged, d => d.Date == "2026-01-01");
        Assert.Equal(3, merged.Count);
        Assert.Equal("2026-04-18", merged[0].Date);
        Assert.Equal(0, merged[0].Metrics.Spend);
        Assert.Equal("2026-04-20", merged[2].Date);
        Assert.Equal(3.5, merged[2].Metrics.Spend);
    }

    [Fact]
    public async Task DailyActivityPaging_CombinesSplitDatesAcrossPages()
    {
        var handler = new MockHttpMessageHandler((req, _) =>
        {
            var query = req.RequestUri!.Query;
            if (query.Contains("page=1"))
            {
                return Task.FromResult(MockHttpMessageHandler.JsonResponse("""
                {
                  "results": [
                    { "date": "2026-04-20", "metrics": { "spend": 1.25, "api_requests": 2 } }
                  ],
                  "metadata": { "has_more": true }
                }
                """));
            }

            return Task.FromResult(MockHttpMessageHandler.JsonResponse("""
            {
              "results": [
                { "date": "2026-04-20", "metrics": { "spend": 2.75, "api_requests": 3 } }
              ],
              "metadata": { "has_more": false }
            }
            """));
        });

        using var client = new HttpClient(handler);
        using var api = new ApiService(client);
        var start = new DateTimeOffset(2026, 4, 19, 0, 0, 0, TimeSpan.Zero);
        var end = new DateTimeOffset(2026, 4, 20, 0, 0, 0, TimeSpan.Zero);
        var res = await api.FetchDailyActivityAsync("https://proxy.example.com", "sk-test", "u1", start, end);

        Assert.Single(res.Value);
        Assert.Equal(4.0, res.Value[0].Metrics.Spend, 6);
        Assert.Equal(5, res.Value[0].Metrics.ApiRequests);
    }

    [Fact]
    public void ModelRange_ComputesMondayToSundayWeeksAndLast28()
    {
        // 2026-04-15 is a Wednesday
        var now = new DateTimeOffset(2026, 4, 15, 10, 0, 0, TimeSpan.Zero);
        var thisWeek = ModelRange.ThisWeek.DateRange(now, TimeZoneInfo.Utc);
        Assert.Equal("2026-04-13", thisWeek.Start);
        Assert.Equal("2026-04-20", thisWeek.End);

        var lastWeek = ModelRange.LastWeek.DateRange(now, TimeZoneInfo.Utc);
        Assert.Equal("2026-04-06", lastWeek.Start);
        Assert.Equal("2026-04-13", lastWeek.End);

        var thisMonth = ModelRange.ThisMonth.DateRange(now, TimeZoneInfo.Utc);
        Assert.Equal("2026-04-01", thisMonth.Start);
        Assert.Equal("2026-05-01", thisMonth.End);

        var last28 = ModelRange.Last28.DateRange(now, TimeZoneInfo.Utc);
        Assert.Equal("2026-03-19", last28.Start);
        Assert.Equal("2026-04-16", last28.End);
    }

    [Fact]
    public void DailyCostBreakdown_AndCsv_SanitizeFormulaInjectionAndUnattributed()
    {
        var day = new DailySpendData(
            "2026-04-15",
            new SpendMetrics(Spend: 10.0),
            new DailyBreakdown(new Dictionary<string, ModelGroupBreakdown>
            {
                ["=SUM(A1:A2)"] = new(new SpendMetrics(Spend: 7.0)),
                ["gpt-4o"] = new(new SpendMetrics(Spend: 2.0))
            }));

        var row = DailyCostBreakdown.Row(day);
        Assert.Equal(3, row.Parts.Count);
        Assert.Equal("=SUM(A1:A2)", row.Parts[0].Name);
        Assert.Equal(DailyCostBreakdown.OtherName, row.Parts[2].Name);
        Assert.Equal(1.0, row.Parts[2].Spend, 6);

        var csv = DailyCostCsv.Text([row]);
        Assert.Contains("2026-04-15,'=SUM(A1:A2),7\r\n", csv);
        Assert.Contains("2026-04-15,Total,10\r\n", csv);
    }

    [Fact]
    public void DashboardStats_AndFormat_ComputeSummaryAndModelShare()
    {
        var now = new DateTimeOffset(2026, 4, 15, 12, 0, 0, TimeSpan.Zero);
        var data = new[]
        {
            new DailySpendData("2026-04-14", new SpendMetrics(Spend: 4, PromptTokens: 1000, CompletionTokens: 500, TotalTokens: 1500, SuccessfulRequests: 9, FailedRequests: 1, ApiRequests: 10),
                new DailyBreakdown(new Dictionary<string, ModelGroupBreakdown>
                {
                    ["claude"] = new(new SpendMetrics(Spend: 3)),
                    ["gpt"] = new(new SpendMetrics(Spend: 1))
                })),
            new DailySpendData("2026-04-15", new SpendMetrics(Spend: 6, PromptTokens: 2000, CompletionTokens: 500, TotalTokens: 2500, SuccessfulRequests: 10, FailedRequests: 0, ApiRequests: 10),
                new DailyBreakdown(new Dictionary<string, ModelGroupBreakdown>
                {
                    ["claude"] = new(new SpendMetrics(Spend: 4)),
                    ["gemini"] = new(new SpendMetrics(Spend: 2))
                }))
        };

        var summary = DashboardStats.Summary(data, ModelRange.ThisMonth, now, TimeZoneInfo.Utc);
        Assert.Equal(10.0, summary.TotalSpend, 6);
        Assert.Equal(2, summary.ActiveDays);
        Assert.Equal(5.0, summary.AvgPerActiveDay, 6);
        Assert.Equal("2026-04-15", summary.TopDay!.Date);
        Assert.Equal("claude", summary.TopModel);
        Assert.Equal(5.0, summary.FailureRate, 6);

        var top1 = DashboardStats.ModelShare(data, top: 1);
        Assert.Equal(2, top1.Count);
        Assert.Equal("claude", top1[0].Name);
        Assert.Equal(DashboardStats.OtherName, top1[1].Name);
        Assert.Equal(3.0, top1[1].Spend, 6);

        Assert.Equal("$10.00", DashboardFormat.Dollars(10));
        Assert.Equal("$5.50", DashboardFormat.AxisDollars(5.5, maxValue: 8));
        Assert.Equal("$15", DashboardFormat.AxisDollars(15, maxValue: 20));
        Assert.Equal("25.0%", DashboardFormat.Share(25, 100));
        Assert.Equal("–", DashboardFormat.Share(25, 0));
    }

    [Fact]
    public void FakeDailyActivity_AndModelSpendScale_ProduceConsistentTotals()
    {
        var items = FakeDailyActivity.Generate(daysPassed: 10, totalSpend: 50.0, random: new Random(42));
        Assert.Equal(10, items.Count);
        foreach (var day in items)
        {
            var sumTokens = day.Breakdown!.PerModel.Values.Sum(v => v.Metrics.TotalTokens);
            Assert.Equal(day.Metrics.TotalTokens, sumTokens);
        }

        Assert.Equal(0.5, ModelSpendScale.Fraction(5, 10), 6);
        Assert.Equal(0.0, ModelSpendScale.Fraction(5, 0), 6);
        Assert.Equal(1.0, ModelSpendScale.Fraction(15, 10), 6);
    }

    [Fact]
    public void DailySpendHover_ReturnsZeroInsideRangeAndNullOutside()
    {
        var day1 = new DateTimeOffset(2026, 4, 10, 0, 0, 0, TimeSpan.Zero);
        var day3 = new DateTimeOffset(2026, 4, 12, 0, 0, 0, TimeSpan.Zero);
        var points = new[]
        {
            new SpendPoint("1", day1, 4.5),
            new SpendPoint("3", day3, 8.0)
        };

        var middle = DailySpendHover.ValueAt(new DateTimeOffset(2026, 4, 11, 12, 0, 0, TimeSpan.Zero), points, TimeZoneInfo.Utc);
        Assert.NotNull(middle);
        Assert.Equal(0.0, middle!.Amount);

        var outside = DailySpendHover.ValueAt(new DateTimeOffset(2026, 4, 15, 12, 0, 0, TimeSpan.Zero), points, TimeZoneInfo.Utc);
        Assert.Null(outside);
        Assert.Equal("$0.00", DailySpendHover.AmountText(-0.0));
    }
}
