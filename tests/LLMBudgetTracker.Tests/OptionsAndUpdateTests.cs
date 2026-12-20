using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.ViewModels;
using Xunit;

namespace LLMBudgetTracker.Tests;

public sealed class OptionsAndUpdateTests
{
    [Fact]
    public void MenuBarIconStyle_AndLinePosition_RoundTripStorage()
    {
        var store = new InMemorySettingsStore();
        Assert.Equal(MenuBarIconStyle.Bar, MenuBarIconStyleExtensions.Load(store));
        Assert.Equal(MenuBarLinePosition.Below, MenuBarLinePositionExtensions.Load(store));

        MenuBarIconStyle.Ring.Save(store);
        MenuBarLinePosition.Above.Save(store);

        Assert.Equal(MenuBarIconStyle.Ring, MenuBarIconStyleExtensions.Load(store));
        Assert.Equal(MenuBarLinePosition.Above, MenuBarLinePositionExtensions.Load(store));
    }

    [Fact]
    public void UpdatePolicy_EnforcesSemVerAnd12HourMaturity()
    {
        var now = new DateTimeOffset(2026, 5, 10, 18, 0, 0, TimeSpan.Zero);
        var youngRelease = new ReleaseInfo("v0.0.11", now.AddHours(-6));
        var matureRelease = new ReleaseInfo("v0.0.11", now.AddHours(-13));

        Assert.Null(UpdatePolicy.AvailableUpdate("0.0.10", youngRelease, dismissedVersion: null, now));
        var available = UpdatePolicy.AvailableUpdate("0.0.10", matureRelease, dismissedVersion: null, now);
        Assert.NotNull(available);
        Assert.Equal("0.0.11", available!.Version);
        Assert.Null(UpdatePolicy.AvailableUpdate("0.0.10", matureRelease, dismissedVersion: "0.0.11", now));
        Assert.Null(UpdatePolicy.AvailableUpdate("0.0.11", matureRelease, dismissedVersion: null, now));
    }

    [Fact]
    public async Task UpdateViewModel_ChecksDismissesAndCopiesCommands()
    {
        var now = new DateTimeOffset(2026, 5, 10, 18, 0, 0, TimeSpan.Zero);
        var settings = new InMemorySettingsStore();
        var clipboard = new FakeClipboardService();
        var checker = new FakeUpdateChecker
        {
            Handler = _ => Task.FromResult(new ReleaseInfo("v0.0.12", now.AddHours(-24)))
        };

        using var vm = new UpdateViewModel(settings, checker, currentVersion: "0.0.10", clipboard: clipboard, now: () => now);
        await vm.CheckIfDueAsync(now);

        Assert.Equal(1, checker.CallCount);
        Assert.NotNull(vm.AvailableUpdate);
        Assert.Equal("0.0.12", vm.AvailableUpdate!.Version);

        vm.CopyCommands();
        Assert.Equal(UpdateViewModel.UpdateCommand, clipboard.LastText);

        vm.Dismiss();
        Assert.Null(vm.AvailableUpdate);
    }

    [Fact]
    public async Task BudgetViewModel_DevModeInjectsSyntheticBudgetAndActivity()
    {
        var settings = new InMemorySettingsStore();
        var secrets = new InMemorySecretStore();
        var encrypted = new InMemoryEncryptedStore();
        using var net = new FakeNetworkMonitor(connected: true);
        var lifecycle = new FakeLifecycleService();

        using var vm = new BudgetViewModel(
            settings,
            secrets,
            encrypted,
            net,
            lifecycle,
            startTimerImmediately: false);

        vm.DevMode.IsEnabled = true;
        vm.DevMode.Spend = 45.50;
        vm.DevMode.MaxBudget = 100.0;
        vm.DailyActivityEnabled = true;

        await vm.RefreshAsync();

        Assert.Equal(AppLoadState.Loaded, vm.AppState);
        Assert.NotNull(vm.BudgetInfo);
        Assert.Equal(45.50, vm.BudgetInfo!.Spend, 6);
        Assert.True(vm.DailyActivity.Count >= 28);
        Assert.NotEmpty(vm.AvailableModelGroups);
    }
}
