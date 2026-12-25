using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;
using LLMBudgetTracker.Core.ViewModels;
using Xunit;

namespace LLMBudgetTracker.Tests;

public sealed class AntigravityViewModelAndNotificationsTests
{
    [Fact]
    public void NotificationEvaluator_FiresOncePerThresholdAndResetPerCycle()
    {
        var evaluator = new AntigravityNotificationEvaluator();
        var t0 = new DateTimeOffset(2026, 12, 20, 20, 0, 0, TimeSpan.Zero);
        var reset1 = t0.AddHours(4);

        AntigravityUsageSnapshot MakeSnap(double rem, DateTimeOffset? reset) => new(
            CapturedAt: t0,
            Description: "",
            Groups:
            [
                new AntigravityQuotaGroup(
                    "Gemini Models",
                    "",
                    ["Gemini Neon"],
                    [new AntigravityQuotaBucket("gemini-5h", "5h", "5h", rem, reset, null)])
            ],
            ActiveModel: null);

        // Disabled -> emits nothing
        Assert.Empty(evaluator.Evaluate(MakeSnap(0.15, reset1), notificationsEnabled: false));

        // Drop to 18% -> fires 20% warning once
        var warn1 = evaluator.Evaluate(MakeSnap(0.18, reset1), notificationsEnabled: true);
        Assert.Single(warn1);
        Assert.True(warn1[0].IsWarning);
        Assert.Contains("Low", warn1[0].Title);

        // Repeated poll at 16% in same cycle -> no duplicate spam
        Assert.Empty(evaluator.Evaluate(MakeSnap(0.16, reset1), notificationsEnabled: true));

        // Drop to 4% -> fires critical warning once
        var crit = evaluator.Evaluate(MakeSnap(0.04, reset1), notificationsEnabled: true);
        Assert.Single(crit);
        Assert.Contains("Critical", crit[0].Title);
        Assert.Empty(evaluator.Evaluate(MakeSnap(0.02, reset1), notificationsEnabled: true));

        // Window resets to 100% with new reset time -> fires Reset notification
        var resetAlerts = evaluator.Evaluate(MakeSnap(1.0, reset1.AddHours(5)), notificationsEnabled: true);
        Assert.Single(resetAlerts);
        Assert.False(resetAlerts[0].IsWarning);
        Assert.Contains("Reset", resetAlerts[0].Title);
    }

    [Fact]
    public void SnapshotCache_EncryptsPersistsDeduplicatesAndPrunes()
    {
        var store = new InMemoryEncryptedStore();
        var t0 = new DateTimeOffset(2026, 12, 20, 20, 0, 0, TimeSpan.Zero);

        var snap1 = AntigravityUsageParser.ParseUsageJson(AntigravityParserAndPacingTests.LiveUsageJsonFixture, t0);
        var list = AntigravitySnapshotCache.Record(store, [], snap1);
        Assert.Single(list);

        // Identical sample 2 minutes later is collapsed (not duplicated)
        var snap2 = AntigravityUsageParser.ParseUsageJson(AntigravityParserAndPacingTests.LiveUsageJsonFixture, t0.AddMinutes(2));
        list = AntigravitySnapshotCache.Record(store, list, snap2);
        Assert.Single(list);

        // Sample 15 minutes later is recorded as a new point
        var snap3 = AntigravityUsageParser.ParseUsageJson(AntigravityParserAndPacingTests.LiveUsageJsonFixture, t0.AddMinutes(15));
        list = AntigravitySnapshotCache.Record(store, list, snap3);
        Assert.Equal(2, list.Count);

        // Reloads from encrypted store
        var loaded = AntigravitySnapshotCache.Load(store);
        Assert.Equal(2, loaded.Count);

        // Clear removes key
        AntigravitySnapshotCache.Clear(store);
        Assert.Empty(AntigravitySnapshotCache.Load(store));
    }

    [Fact]
    public async Task AntigravityViewModel_SupportsTrayModesFloatingRowsModelsAndDevMode()
    {
        var now = new DateTimeOffset(2026, 12, 20, 20, 45, 0, TimeSpan.Zero);
        var settings = new InMemorySettingsStore();
        var encrypted = new InMemoryEncryptedStore();
        var devMode = new DevModeSettings(settings);
        var logger = new RequestLogger(encrypted, () => now);
        var notifications = new FakeNotificationService();
        var cli = new FakeAntigravityCliClient
        {
            UsageHandler = (_, _) =>
            {
                var snap = AntigravityUsageParser.ParseUsageJson(
                    AntigravityParserAndPacingTests.LiveUsageJsonFixture,
                    now,
                    "Gemini Neon (High)");
                return Task.FromResult(new AntigravityCliUsageResult(snap, AntigravityParserAndPacingTests.LiveUsageJsonFixture, @"C:\tools\agy.exe"));
            },
            ModelsHandler = (_, _) => Task.FromResult<IReadOnlyList<AntigravityModelVariant>>(
                [new("gemini-4-neon-high", "Gemini Neon (High)", "Gemini Neon", "High")])
        };

        var vm = new AntigravityViewModel(settings, encrypted, cli, devMode, logger, notifications, () => now);
        Assert.True(vm.IsEnabled); // Auto-enabled because CLI was detected
        Assert.False(vm.NotificationsEnabled); // Opt-in default off

        await vm.RefreshAsync();
        Assert.Equal(AppLoadState.Loaded, vm.AppState);
        Assert.Equal(1, cli.UsageCalls);
        Assert.Equal(0, cli.ModelsCalls); // On-demand only!
        Assert.Single(vm.History);

        // Auto most-constrained single tray slot
        var autoSlots = vm.GetTraySlots(showRemaining: true, includeBadge: true);
        Assert.Single(autoSlots);
        Assert.Equal("gemini-weekly", autoSlots[0].BucketId);
        Assert.Equal("G", autoSlots[0].BadgeText);

        // Pinned bucket mode
        vm.TrayMode = AntigravityTrayMode.SinglePinnedBucket;
        vm.PinnedBucketId = FloatingMetricKeys.Gemini5h;
        var pinnedSlots = vm.GetTraySlots(showRemaining: true, includeBadge: true);
        Assert.Single(pinnedSlots);
        Assert.Equal("gemini-5h", pinnedSlots[0].BucketId);
        Assert.Equal("5h", pinnedSlots[0].BadgeText);

        // Separate icon per metric mode
        vm.TrayMode = AntigravityTrayMode.SeparateIconPerMetric;
        vm.ExtraTrayBuckets = [FloatingMetricKeys.Gemini5h, FloatingMetricKeys.GeminiWeekly];
        var splitSlots = vm.GetTraySlots(showRemaining: true, includeBadge: true);
        Assert.Equal(2, splitSlots.Count);
        Assert.Equal("5h", splitSlots[0].BadgeText);
        Assert.Equal("W", splitSlots[1].BadgeText);

        // Floating widget rows filtered to enabled metrics
        var enabledSet = new HashSet<string>([FloatingMetricKeys.Gemini5h, FloatingMetricKeys.GeminiWeekly]);
        var rows = vm.GetFloatingWidgetRows(enabledSet, showRemaining: true);
        Assert.Equal(2, rows.Count);
        Assert.Equal("5h", rows[0].ShortLabel);
        Assert.Equal("Wk", rows[1].ShortLabel);

        // On-demand model loading
        await vm.LoadModelsAsync();
        Assert.Equal(1, cli.ModelsCalls);
        Assert.Single(vm.AvailableModels);

        // Dev Mode injects synthetic snapshot & 16-point trend history without invoking CLI
        devMode.IsEnabled = true;
        devMode.AgGemini5hRemainingPct = 15.0;
        await vm.RefreshAsync();
        Assert.Equal(1, cli.UsageCalls); // Did not call CLI again
        Assert.Equal(15.0, vm.Snapshot!.FindBucket(FloatingMetricKeys.Gemini5h)!.RemainingPercent, 1);
        Assert.True(vm.History.Count >= 10);
    }

    [Fact]
    public void AntigravityViewModel_IsActiveGatesTrayAndWidgetOnCliOrDevMode()
    {
        var now = new DateTimeOffset(2026, 4, 17, 12, 0, 0, TimeSpan.Zero);
        var settings = new InMemorySettingsStore();
        var encrypted = new InMemoryEncryptedStore();
        var devMode = new DevModeSettings(settings);
        var logger = new RequestLogger(encrypted, () => now);
        var cli = new FakeAntigravityCliClient { DetectedPath = null };

        var vm = new AntigravityViewModel(settings, encrypted, cli, devMode, logger, notifications: null, () => now);
        Assert.False(vm.IsConfigured);
        Assert.False(vm.IsEnabled);
        Assert.False(vm.IsActive);

        // Even when manually enabled, missing CLI means inactive and no tray/widget outputs.
        vm.IsEnabled = true;
        Assert.False(vm.IsConfigured);
        Assert.False(vm.IsActive);
        Assert.Empty(vm.GetTraySlots(showRemaining: true, includeBadge: true));
        Assert.Empty(vm.GetFloatingWidgetRows(new HashSet<string>([FloatingMetricKeys.Gemini5h]), showRemaining: true));

        // Detecting the CLI activates it immediately.
        cli.DetectedPath = @"C:\Tools\agy.exe";
        vm.RefreshCliDetection();
        Assert.True(vm.IsConfigured);
        Assert.True(vm.IsActive);
        Assert.Single(vm.GetTraySlots(showRemaining: true, includeBadge: true));
        Assert.Single(vm.GetFloatingWidgetRows(new HashSet<string>([FloatingMetricKeys.Gemini5h]), showRemaining: true));

        // Disabling deactivates even when CLI is detected.
        vm.IsEnabled = false;
        Assert.True(vm.IsConfigured);
        Assert.False(vm.IsActive);
        Assert.Empty(vm.GetTraySlots(showRemaining: true, includeBadge: true));
        Assert.Empty(vm.GetFloatingWidgetRows(new HashSet<string>([FloatingMetricKeys.Gemini5h]), showRemaining: true));

        // Dev Mode counts as configured when enabled.
        cli.DetectedPath = null;
        vm.RefreshCliDetection();
        vm.IsEnabled = true;
        Assert.False(vm.IsActive);
        devMode.IsEnabled = true;
        Assert.True(vm.IsConfigured);
        Assert.True(vm.IsActive);
        Assert.Single(vm.GetTraySlots(showRemaining: true, includeBadge: true));
    }

    [Fact]
    public void BudgetViewModel_DefaultsTo15MinuteRefreshAndMultiProviderFlags()
    {
        var settings = new InMemorySettingsStore();
        var secrets = new InMemorySecretStore();
        var encrypted = new InMemoryEncryptedStore();
        using var net = new FakeNetworkMonitor(connected: true);
        var lifecycle = new FakeLifecycleService();

        using var vm = new BudgetViewModel(settings, secrets, encrypted, net, lifecycle, startTimerImmediately: false);
        Assert.Equal(15, vm.UpdateIntervalMinutes);
        Assert.True(vm.LiteLLMEnabled);
        Assert.Contains(FloatingMetricKeys.LiteLLM, vm.FloatingWidgetMetrics);
        Assert.Contains(FloatingMetricKeys.Gemini5h, vm.FloatingWidgetMetrics);
        Assert.Contains(FloatingMetricKeys.GeminiWeekly, vm.FloatingWidgetMetrics);
    }
}
