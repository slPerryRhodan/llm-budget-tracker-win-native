using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;
using Xunit;

namespace LLMBudgetTracker.Tests;

public sealed class AntigravityParserAndPacingTests
{
    internal const string LiveUsageJsonFixture = """
        {"conversation_id":"","status":"SUCCESS","response":"Gemini Models\tWeekly Limit Remaining\t85%\t2026-12-26T19:17:54Z\nGemini Models\tFive Hour Limit Remaining\t86%\t2026-12-21T00:10:10Z\nClaude and GPT models\tWeekly Limit Remaining\t100%\t\nClaude and GPT models\tFive Hour Limit Remaining\t100%\t\n","duration_seconds":0,"num_turns":0,"usage":{"input_tokens":0,"output_tokens":0,"thinking_tokens":0,"cache_read_tokens":0,"total_tokens":0},"command":{"name":"usage","data":{"description":"Within each group, models share a weekly limit and a 5-hour limit.","groups":[{"name":"Gemini Models","description":"Models within this group: Gemini Neon, Gemini Carbon, Gemini Helium, Gemini Hydrogen, Orchestrator (Neon), Orchestrator (Carbon)","buckets":[{"id":"gemini-weekly","name":"Weekly Limit Remaining","description":"You have used some of your weekly limit, it will fully refresh in 5 days, 22 hours.","window":"weekly","remaining_fraction":0.8456324934959412,"reset_time":"2026-12-26T19:17:54Z"},{"id":"gemini-5h","name":"Five Hour Limit Remaining","description":"You have used some of your 5-hour limit, it will fully refresh in 3 hours, 25 minutes.","window":"5h","remaining_fraction":0.8645434379577637,"reset_time":"2026-12-21T00:10:10Z"}]},{"name":"Claude and GPT models","description":"Models within this group: Claude Opus 5.5, Claude Sonnet 5.5","buckets":[{"id":"3p-weekly","name":"Weekly Limit Remaining","window":"weekly","remaining_fraction":1},{"id":"3p-5h","name":"Five Hour Limit Remaining","window":"5h","remaining_fraction":1}]}]}}}
        """;

    [Fact]
    public void ParseUsageJson_ParsesLiveSchemaGroupsBucketsModelsAndUnusedState()
    {
        var capturedAt = new DateTimeOffset(2026, 12, 20, 20, 45, 0, TimeSpan.Zero);
        var snapshot = AntigravityUsageParser.ParseUsageJson(LiveUsageJsonFixture, capturedAt, "Gemini Neon (High)");

        Assert.Equal("Gemini Neon (High)", snapshot.ActiveModel);
        Assert.Equal(2, snapshot.Groups.Count);

        var gemini = snapshot.Groups[0];
        Assert.Equal("Gemini Models", gemini.Name);
        Assert.True(gemini.IsGeminiGroup);
        Assert.False(gemini.IsUnused);
        Assert.Equal(6, gemini.Models.Count);
        Assert.Contains("Gemini Neon", gemini.Models);
        Assert.Contains("Orchestrator (Carbon)", gemini.Models);

        // 5h should be sorted before weekly for immediate scannability
        Assert.Equal(2, gemini.Buckets.Count);
        Assert.Equal("gemini-5h", gemini.Buckets[0].Id);
        Assert.Equal("5h", gemini.Buckets[0].Window);
        Assert.Equal(86.45, gemini.Buckets[0].RemainingPercent, 2);
        Assert.NotNull(gemini.Buckets[0].ResetTime);
        Assert.False(gemini.Buckets[0].IsUnused);

        Assert.Equal("gemini-weekly", gemini.Buckets[1].Id);
        Assert.Equal("weekly", gemini.Buckets[1].Window);
        Assert.Equal(84.56, gemini.Buckets[1].RemainingPercent, 2);

        // Unused 3P group has omitted reset_time and remaining_fraction == 1
        var thirdParty = snapshot.Groups[1];
        Assert.Equal("Claude and GPT models", thirdParty.Name);
        Assert.True(thirdParty.IsUnused);
        Assert.Equal(2, thirdParty.Models.Count);
        Assert.All(thirdParty.Buckets, b =>
        {
            Assert.True(b.IsUnused);
            Assert.Null(b.ResetTime);
            Assert.Equal("100%", b.FormatPercent(showRemaining: true));
            Assert.Equal("0%", b.FormatPercent(showRemaining: false));
        });

        // Most constrained ignores 100%-unused 3P buckets and picks gemini-weekly (84.56% < 86.45%)
        var constrained = snapshot.MostConstrainedBucket();
        Assert.NotNull(constrained);
        Assert.Equal("gemini-weekly", constrained!.Id);
    }

    [Fact]
    public void ParseUsageJson_HandlesInformationalWorkspaceSummaryWithoutGroups()
    {
        const string workspaceJson = """
            {"status":"SUCCESS","response":"Gemini Teams Quota: Shared organization quota is active.","command":{"name":"usage","data":{"description":"Gemini Teams Quota","groups":[]}}}
            """;

        var snap = AntigravityUsageParser.ParseUsageJson(workspaceJson, DateTimeOffset.UtcNow);
        Assert.Empty(snap.Groups);
        Assert.Contains("Gemini Teams Quota", snap.InformationalSummary);
    }

    [Fact]
    public void ParseModelsList_SplitsFamiliesAndEffortLevels()
    {
        const string output = """
            Fetching available models...
            gemini-4-neon-high	Gemini Neon (High)
            gemini-4-neon-xhigh	Gemini Neon (XHigh)
            gemini-pro-orchestrator-neon	Orchestrator (Neon)
            claude-opus-5-5-medium	Claude Opus 5.5 (Medium)
            """;

        var models = AntigravityUsageParser.ParseModelsList(output);
        Assert.Equal(4, models.Count);

        Assert.Equal("Gemini Neon", models[0].Family);
        Assert.Equal("High", models[0].EffortLevel);

        Assert.Equal("Gemini Neon", models[1].Family);
        Assert.Equal("XHigh", models[1].EffortLevel);

        // "(Neon)" is part of the model name, not an effort tier
        Assert.Equal("Orchestrator (Neon)", models[2].Family);
        Assert.Null(models[2].EffortLevel);

        Assert.Equal("Claude Opus 5.5", models[3].Family);
        Assert.Equal("Medium", models[3].EffortLevel);
    }

    [Fact]
    public void ParseActiveModelFromSettingsJson_ExtractsModelAndOptionalEffort()
    {
        Assert.Equal(
            "Gemini Neon (High)",
            AntigravityUsageParser.ParseActiveModelFromSettingsJson("""{"model":"Gemini Neon (High)","colorScheme":"dark"}"""));

        Assert.Equal(
            "gemini-4-neon (High)",
            AntigravityUsageParser.ParseActiveModelFromSettingsJson("""{"model":"gemini-4-neon","effort":"high"}"""));

        Assert.Null(AntigravityUsageParser.ParseActiveModelFromSettingsJson("{}"));
        Assert.Null(AntigravityUsageParser.ParseActiveModelFromSettingsJson("not-json"));
    }

    [Fact]
    public void AntigravityPacing_Computes5hWindowPacingAndExhaustion()
    {
        var now = new DateTimeOffset(2026, 12, 20, 20, 0, 0, TimeSpan.Zero);
        // 5h window: 2.5h elapsed (50%), 2.5h left
        var resetAt = now.AddHours(2.5);

        // Used 30% at 50% elapsed -> projected 60% -> UnderPace
        var underBucket = new AntigravityQuotaBucket("gemini-5h", "5h", "5h", 0.70, resetAt, null);
        var underPacing = AntigravityPacing.Make(underBucket, now);
        Assert.Equal(PacingStatus.UnderPace, underPacing.Status);
        Assert.Equal(50.0, underPacing.ExpectedUsedPercent, 1);
        Assert.Equal(60.0, underPacing.ProjectedUsedPercent, 1);

        // Used 75% at 50% elapsed -> projected 150% -> OverPace with projected exhaustion before reset
        var overBucket = new AntigravityQuotaBucket("gemini-5h", "5h", "5h", 0.25, resetAt, null);
        var overPacing = AntigravityPacing.Make(overBucket, now);
        Assert.Equal(PacingStatus.OverPace, overPacing.Status);
        var exhaust = overPacing.ProjectedExhaustionTime(now);
        Assert.NotNull(exhaust);
        Assert.True(exhaust!.Value > now && exhaust.Value < resetAt);

        // Unused bucket at 100% with null reset time -> UnderPace, IsUnused
        var unusedBucket = new AntigravityQuotaBucket("3p-5h", "5h", "5h", 1.0, null, null);
        var unusedPacing = AntigravityPacing.Make(unusedBucket, now);
        Assert.True(unusedPacing.IsUnused);
        Assert.Equal(PacingStatus.UnderPace, unusedPacing.Status);
    }

    [Fact]
    public void AntigravityCsv_UsesInvariantNumbersAndNeutralizesFormulaInjection()
    {
        var ts = new DateTimeOffset(2026, 12, 20, 20, 0, 0, TimeSpan.Zero);
        var entry = new AntigravityHistoryEntry(
            CapturedAtUtc: ts,
            RemainingFractions: new Dictionary<string, double>
            {
                ["gemini-5h"] = 0.8645,
                ["=HYPERLINK(\"http://evil\")"] = 0.5
            },
            ResetTimesUtc: new Dictionary<string, DateTimeOffset?>
            {
                ["gemini-5h"] = ts.AddHours(3),
                ["=HYPERLINK(\"http://evil\")"] = null
            });

        var csv = AntigravityCsv.Export([entry]);
        Assert.Contains("timestamp_utc,bucket_id,remaining_percent,used_percent,reset_time_utc", csv);
        Assert.Contains("2026-12-20T20:00:00Z,gemini-5h,86.45,13.55,2026-12-20T23:00:00Z", csv);
        Assert.Contains("\"'=HYPERLINK(\"\"http://evil\"\")\"", csv);
    }
}
