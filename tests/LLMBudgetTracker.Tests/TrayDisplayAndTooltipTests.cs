using System.Globalization;
using System.Net;
using System.Text;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;
using LLMBudgetTracker.Core.ViewModels;
using Xunit;

namespace LLMBudgetTracker.Tests;

public sealed class TrayDisplayAndTooltipTests
{
    [Theory]
    [InlineData(0.0, "$0")]
    [InlineData(0.49, "$0")]
    [InlineData(0.50, "$1")]
    [InlineData(8.4, "$8")]
    [InlineData(42.5, "$43")]
    [InlineData(99.49, "$99")]
    [InlineData(99.50, "100")]
    [InlineData(128.4, "128")]
    [InlineData(999.49, "999")]
    [InlineData(999.50, "1k")]
    [InlineData(1000.0, "1k")]
    [InlineData(1240.0, "1.2k")]
    [InlineData(9940.0, "9.9k")]
    [InlineData(9950.0, "10k")]
    [InlineData(12400.0, "12k")]
    [InlineData(1250000.0, "1.3M")]
    public void TrayDisplayState_FormatsCompactAmountAcrossRanges(double amount, string expected)
    {
        Assert.Equal(expected, TrayDisplayState.FormatCompactAmount(amount));
    }

    [Fact]
    public void TrayDisplayState_FollowsDisplayModeAndShowRemaining()
    {
        var info = new BudgetInfo("u1", Spend: 30.0, MaxBudget: 100.0, BudgetDuration: "30d", BudgetResetAt: null, UserEmail: null);

        var usedDollar = TrayDisplayState.Build(AppLoadState.Loaded, info, MenuBarDisplayMode.Dollar, showRemaining: false, PacingStatus.UnderPace);
        Assert.Equal("$30", usedDollar.CompactText);
        Assert.Equal(0.30, usedDollar.Progress, 6);
        Assert.True(usedDollar.HasProgress);
        Assert.False(usedDollar.IsError);

        var remainingDollar = TrayDisplayState.Build(AppLoadState.Loaded, info, MenuBarDisplayMode.Dollar, showRemaining: true, PacingStatus.UnderPace);
        Assert.Equal("$70", remainingDollar.CompactText);
        Assert.Equal(0.70, remainingDollar.Progress, 6);
        Assert.True(remainingDollar.HasProgress);

        var usedPct = TrayDisplayState.Build(AppLoadState.Loaded, info, MenuBarDisplayMode.Percentage, showRemaining: false, PacingStatus.OnTrack);
        Assert.Equal("30%", usedPct.CompactText);
        Assert.Equal(0.30, usedPct.Progress, 6);

        var remainingPct = TrayDisplayState.Build(AppLoadState.Loaded, info, MenuBarDisplayMode.Percentage, showRemaining: true, PacingStatus.OnTrack);
        Assert.Equal("70%", remainingPct.CompactText);
        Assert.Equal(0.70, remainingPct.Progress, 6);

        var exactFull = new BudgetInfo("u1", Spend: 100.0, MaxBudget: 100.0, BudgetDuration: "30d", BudgetResetAt: null, UserEmail: null);
        Assert.Equal("100", TrayDisplayState.FormatCompactValue(exactFull, MenuBarDisplayMode.Percentage, showRemaining: false));

        var overFull = new BudgetInfo("u1", Spend: 120.0, MaxBudget: 100.0, BudgetDuration: "30d", BudgetResetAt: null, UserEmail: null);
        Assert.Equal("99+", TrayDisplayState.FormatCompactValue(overFull, MenuBarDisplayMode.Percentage, showRemaining: false));
    }

    [Fact]
    public void TrayDisplayState_HandlesNonNormalStates()
    {
        var notConfigured = TrayDisplayState.Build(AppLoadState.NotConfigured, null, MenuBarDisplayMode.Dollar, false, PacingStatus.Unknown);
        Assert.Equal("--", notConfigured.CompactText);
        Assert.False(notConfigured.IsError);
        Assert.False(notConfigured.HasProgress);

        var loading = TrayDisplayState.Build(AppLoadState.Loading, null, MenuBarDisplayMode.Dollar, false, PacingStatus.Unknown);
        Assert.Equal("...", loading.CompactText);
        Assert.False(loading.IsError);

        var offline = TrayDisplayState.Build(AppLoadState.Offline, null, MenuBarDisplayMode.Dollar, false, PacingStatus.Unknown);
        Assert.Equal("...", offline.CompactText);
        Assert.False(offline.IsError);

        foreach (var errState in new[] { AppLoadState.AuthError, AppLoadState.NetworkError, AppLoadState.InvalidData, AppLoadState.UnknownError, AppLoadState.RateLimited })
        {
            var err = TrayDisplayState.Build(errState, null, MenuBarDisplayMode.Dollar, false, PacingStatus.Unknown);
            Assert.Equal("!", err.CompactText);
            Assert.True(err.IsError);
            Assert.False(err.HasProgress);
        }

        var noBudgetInfo = new BudgetInfo("u1", Spend: 12.4, MaxBudget: null, BudgetDuration: null, BudgetResetAt: null, UserEmail: null);
        var noBudget = TrayDisplayState.Build(AppLoadState.NoBudget, noBudgetInfo, MenuBarDisplayMode.Percentage, showRemaining: true, PacingStatus.Unknown);
        Assert.Equal("$12", noBudget.CompactText);
        Assert.Equal(0.0, noBudget.Progress, 6);
        Assert.False(noBudget.HasProgress);
        Assert.False(noBudget.IsError);
    }

    [Fact]
    public async Task BudgetViewModel_TooltipsAlwaysIncludeAppTitleAndMirrorTrayState()
    {
        var now = new DateTimeOffset(2026, 5, 10, 12, 0, 0, TimeSpan.Zero);
        var settings = new InMemorySettingsStore();
        var secrets = new InMemorySecretStore();
        var encrypted = new InMemoryEncryptedStore();
        using var net = new FakeNetworkMonitor(connected: true);
        var lifecycle = new FakeLifecycleService();

        var handler = new MockHttpMessageHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath == "/key/info")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"info":{"user_id":"u1","spend":25.5,"max_budget":100.0,"budget_duration":"30d","budget_reset_at":"2026-05-25T12:00:00Z"}}""", Encoding.UTF8, "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"user_id":"u1","spend":25.5,"max_budget":100.0,"budget_duration":"30d","budget_reset_at":"2026-05-25T12:00:00Z"}""", Encoding.UTF8, "application/json")
            });
        });

        using var client = new HttpClient(handler);
        using var api = new ApiService(client, () => now);
        using var vm = new BudgetViewModel(settings, secrets, encrypted, net, lifecycle, api: api, now: () => now, startTimerImmediately: false);

        // NotConfigured includes title
        await vm.RefreshAsync();
        Assert.Equal(BudgetViewModel.AppTitle, vm.MenuBarTooltipTitle);
        Assert.StartsWith("LLM Budget Tracker\n", vm.MenuBarTooltip);
        Assert.Contains("Not configured", vm.MenuBarTooltip);
        Assert.Equal("--", vm.TrayDisplayState.CompactText);

        // Loaded state includes title and full details
        vm.EndpointUrl = "https://proxy.example.com";
        secrets.Save("sk-key");
        await vm.RefreshAsync();

        Assert.Equal(AppLoadState.Loaded, vm.AppState);
        Assert.StartsWith("LLM Budget Tracker\n", vm.MenuBarTooltip);
        Assert.Contains("Used: $25.50 of $100.00", vm.MenuBarTooltip);
        Assert.Contains("Remaining: $74.50", vm.MenuBarTooltip);
        Assert.Contains("Reset in:", vm.MenuBarTooltip);
        Assert.Contains("Status:", vm.MenuBarTooltip);
        Assert.Contains("Projected by reset:", vm.MenuBarTooltip);

        // Tray state tracks ShowRemaining and DisplayMode identically to progress bar
        vm.DisplayMode = MenuBarDisplayMode.Dollar;
        vm.ShowRemaining = false;
        Assert.Equal("$26", vm.TrayDisplayState.CompactText);
        Assert.Equal(vm.BudgetPercentage, vm.TrayDisplayState.Progress, 6);

        vm.ShowRemaining = true;
        Assert.Equal("$75", vm.TrayDisplayState.CompactText);
        Assert.Equal(vm.BudgetPercentage, vm.TrayDisplayState.Progress, 6);

        vm.DisplayMode = MenuBarDisplayMode.Percentage;
        Assert.Equal("75%", vm.TrayDisplayState.CompactText);

        vm.ShowRemaining = false;
        Assert.Equal("26%", vm.TrayDisplayState.CompactText);
    }

    [Fact]
    public async Task Formatting_RemainsCultureInvariantUnderCommaDecimalLocale()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            Assert.Equal("1.2k", TrayDisplayState.FormatCompactAmount(1240.0));

            var now = new DateTimeOffset(2026, 5, 10, 12, 0, 0, TimeSpan.Zero);
            var settings = new InMemorySettingsStore();
            var secrets = new InMemorySecretStore();
            var encrypted = new InMemoryEncryptedStore();
            using var net = new FakeNetworkMonitor(connected: true);
            var lifecycle = new FakeLifecycleService();

            using var vm = new BudgetViewModel(settings, secrets, encrypted, net, lifecycle, now: () => now, startTimerImmediately: false);
            vm.DevMode.IsEnabled = true;
            vm.DevMode.Spend = 12.34;
            vm.DevMode.MaxBudget = 50.0;
            await vm.RefreshAsync();

            Assert.StartsWith("LLM Budget Tracker\n", vm.MenuBarTooltip);
            Assert.Contains("Used: $12.34 of $50.00", vm.MenuBarTooltip);
            Assert.Contains("Remaining: $37.66", vm.MenuBarTooltip);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }
}
