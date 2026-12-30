using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.ViewModels;
using Xunit;

namespace LLMBudgetTracker.Tests;

public sealed class TaskbarDockingTests
{
    [Fact]
    public void TaskbarLayoutAndStyleOptions_RoundTripStorageWithDefaults()
    {
        var store = new InMemorySettingsStore();
        Assert.Equal(TaskbarWidgetLayoutMode.HorizontalStrip, TaskbarWidgetLayoutModeExtensions.Load(store));
        Assert.Equal(DockedWidgetVisualStyle.NativeTaskbarBlend, DockedWidgetVisualStyleExtensions.Load(store));

        TaskbarWidgetLayoutMode.CompactStack.Save(store);
        DockedWidgetVisualStyle.SmokedGlassPill.Save(store);

        Assert.Equal(TaskbarWidgetLayoutMode.CompactStack, TaskbarWidgetLayoutModeExtensions.Load(store));
        Assert.Equal(DockedWidgetVisualStyle.SmokedGlassPill, DockedWidgetVisualStyleExtensions.Load(store));
    }

    [Fact]
    public void FloatingLayoutAndStyleOptions_RoundTripStorageWithIndependentDefaults()
    {
        var store = new InMemorySettingsStore();

        // Floating defaults differ from docked defaults: Row stack + Smoked glass pill.
        Assert.Equal(FloatingWidgetLayoutMode.VerticalStack, FloatingWidgetLayoutModeExtensions.Load(store));
        Assert.Equal(DockedWidgetVisualStyle.SmokedGlassPill, DockedWidgetVisualStyleExtensions.LoadFloating(store));
        Assert.Equal("Row stack", FloatingWidgetLayoutMode.VerticalStack.Label());
        Assert.Equal("Horizontal strip", FloatingWidgetLayoutMode.HorizontalStrip.Label());
        Assert.Equal("Borderless blend", DockedWidgetVisualStyle.NativeTaskbarBlend.Label());
        Assert.Equal("Smoked glass pill", DockedWidgetVisualStyle.SmokedGlassPill.Label());

        // Saving floating preferences does not alter docked defaults.
        FloatingWidgetLayoutMode.HorizontalStrip.Save(store);
        DockedWidgetVisualStyle.NativeTaskbarBlend.SaveFloating(store);

        Assert.Equal(FloatingWidgetLayoutMode.HorizontalStrip, FloatingWidgetLayoutModeExtensions.Load(store));
        Assert.Equal(DockedWidgetVisualStyle.NativeTaskbarBlend, DockedWidgetVisualStyleExtensions.LoadFloating(store));
        Assert.Equal(TaskbarWidgetLayoutMode.HorizontalStrip, TaskbarWidgetLayoutModeExtensions.Load(store));
        Assert.Equal(DockedWidgetVisualStyle.NativeTaskbarBlend, DockedWidgetVisualStyleExtensions.Load(store));

        // Reset App key list covers all new floating layout/style/size keys.
        Assert.Contains(StorageKeys.App.FloatingWidgetLayout, StorageKeys.AllKeys);
        Assert.Contains(StorageKeys.App.FloatingWidgetVisualStyle, StorageKeys.AllKeys);
        Assert.Contains(StorageKeys.App.FloatingWidgetHorizontalWidth, StorageKeys.AllKeys);
        Assert.Contains(StorageKeys.App.FloatingWidgetHorizontalHeight, StorageKeys.AllKeys);
    }

    [Fact]
    public void BudgetViewModel_PersistsFloatingLayoutAndStyleIndependentlyOfDocked()
    {
        var settings = new InMemorySettingsStore();
        var secrets = new InMemorySecretStore();
        var encrypted = new InMemoryEncryptedStore();
        using var net = new FakeNetworkMonitor(connected: true);
        var lifecycle = new FakeLifecycleService();

        var changedProps = new List<string>();
        using (var vm = new BudgetViewModel(settings, secrets, encrypted, net, lifecycle, startTimerImmediately: false))
        {
            Assert.Equal(FloatingWidgetLayoutMode.VerticalStack, vm.FloatingWidgetLayout);
            Assert.Equal(DockedWidgetVisualStyle.SmokedGlassPill, vm.FloatingWidgetStyle);
            Assert.Equal(TaskbarWidgetLayoutMode.HorizontalStrip, vm.TaskbarWidgetLayout);
            Assert.Equal(DockedWidgetVisualStyle.NativeTaskbarBlend, vm.DockedWidgetStyle);

            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is not null) changedProps.Add(e.PropertyName);
            };

            vm.FloatingWidgetLayout = FloatingWidgetLayoutMode.HorizontalStrip;
            vm.FloatingWidgetStyle = DockedWidgetVisualStyle.NativeTaskbarBlend;
            vm.DockedWidgetStyle = DockedWidgetVisualStyle.SmokedGlassPill;
            vm.TaskbarWidgetLayout = TaskbarWidgetLayoutMode.CompactStack;
        }

        Assert.Contains(nameof(BudgetViewModel.FloatingWidgetLayout), changedProps);
        Assert.Contains(nameof(BudgetViewModel.FloatingWidgetStyle), changedProps);

        using (var reloaded = new BudgetViewModel(settings, secrets, encrypted, net, lifecycle, startTimerImmediately: false))
        {
            Assert.Equal(FloatingWidgetLayoutMode.HorizontalStrip, reloaded.FloatingWidgetLayout);
            Assert.Equal(DockedWidgetVisualStyle.NativeTaskbarBlend, reloaded.FloatingWidgetStyle);
            Assert.Equal(TaskbarWidgetLayoutMode.CompactStack, reloaded.TaskbarWidgetLayout);
            Assert.Equal(DockedWidgetVisualStyle.SmokedGlassPill, reloaded.DockedWidgetStyle);
        }
    }

    [Fact]
    public void ComputeVerticalFit_CentersCleanlyInsideWin11AndWin10Taskbars()
    {
        var win11Taskbar = new LayoutRect(0, 1032, 1920, 48);
        var (top11, height11) = TaskbarPlacementPolicy.ComputeVerticalFit(win11Taskbar);
        Assert.InRange(height11, 34, 42);
        Assert.Equal(win11Taskbar.Top + (win11Taskbar.Height - height11) / 2.0, top11, 3);

        var win10Taskbar = new LayoutRect(0, 1040, 1920, 40);
        var (top10, height10) = TaskbarPlacementPolicy.ComputeVerticalFit(win10Taskbar);
        Assert.InRange(height10, 26, 36);
        Assert.Equal(win10Taskbar.Top + (win10Taskbar.Height - height10) / 2.0, top10, 3);
    }

    [Fact]
    public void ComputeAutoHorizontalLeft_PrefersEmptyGapJustLeftOfSystemTray()
    {
        var taskbar = new LayoutRect(0, 1032, 1920, 48);
        var occupied = new List<LayoutRect>
        {
            new(0, 1032, 1920, 48),   // Full-bar container span -> ignored
            new(12, 1036, 120, 40),   // Widgets button on far left
            new(700, 1036, 520, 40),  // Centered Start + pinned app icons (700..1220)
            new(1680, 1032, 240, 48)  // System tray + clock (1680..1920)
        };

        var left = TaskbarPlacementPolicy.ComputeAutoHorizontalLeft(
            taskbar,
            occupied,
            widgetWidth: 180,
            systemTrayLeft: 1680);

        // Expect placed directly left of system tray (1680 - 8 gap - 180 width = 1492)
        Assert.Equal(1680 - TaskbarPlacementPolicy.HorizontalGapPadding - 180, left, 3);
    }

    [Fact]
    public void ComputeAutoHorizontalLeft_PicksOtherFittingGapWhenTraySideIsTooCrowded()
    {
        var taskbar = new LayoutRect(0, 1032, 1920, 48);
        var occupied = new List<LayoutRect>
        {
            new(600, 1036, 1020, 40), // Pinned icons run up to 1620 (only ~60px before tray)
            new(1680, 1032, 240, 48)  // System tray at 1680..1920
        };

        var left = TaskbarPlacementPolicy.ComputeAutoHorizontalLeft(
            taskbar,
            occupied,
            widgetWidth: 200,
            systemTrayLeft: 1680);

        // Should fall back to the large left gap (8..592), right-aligned inside that gap (592 - 200 = 392)
        Assert.True(left >= taskbar.Left + TaskbarPlacementPolicy.EdgePadding);
        Assert.True(left + 200 <= 600 - TaskbarPlacementPolicy.HorizontalGapPadding + 0.1);
    }

    [Fact]
    public void ClampHorizontalOffset_StaysWithinTaskbarPadding()
    {
        var taskbar = new LayoutRect(1920, 1032, 1920, 48);
        Assert.Equal(TaskbarPlacementPolicy.EdgePadding, TaskbarPlacementPolicy.ClampHorizontalOffset(taskbar, -50, 160), 3);
        Assert.Equal(1920 - 160 - TaskbarPlacementPolicy.EdgePadding, TaskbarPlacementPolicy.ClampHorizontalOffset(taskbar, 2500, 160), 3);
        Assert.Equal(400, TaskbarPlacementPolicy.ClampHorizontalOffset(taskbar, 400, 160), 3);
    }

    [Fact]
    public void DragDockAndUndockTransitions_HandleBottomAndTopTaskbars()
    {
        var bottomBar = new LayoutRect(0, 1032, 1920, 48);
        Assert.True(TaskbarPlacementPolicy.ShouldDockOnRelease(new LayoutRect(1200, 1044, 120, 24), bottomBar));
        Assert.False(TaskbarPlacementPolicy.ShouldDockOnRelease(new LayoutRect(1200, 960, 120, 24), bottomBar));

        Assert.False(TaskbarPlacementPolicy.ShouldUndockFromTaskbar(1040, bottomBar));
        Assert.False(TaskbarPlacementPolicy.ShouldUndockFromTaskbar(1015, bottomBar));
        Assert.True(TaskbarPlacementPolicy.ShouldUndockFromTaskbar(995, bottomBar));

        var topBar = new LayoutRect(0, 0, 1920, 48);
        Assert.False(TaskbarPlacementPolicy.ShouldUndockFromTaskbar(60, topBar));
        Assert.True(TaskbarPlacementPolicy.ShouldUndockFromTaskbar(80, topBar));
    }

    [Fact]
    public void BudgetViewModel_DefaultsWidgetOffAndPersistsDockSettings()
    {
        var settings = new InMemorySettingsStore();
        var secrets = new InMemorySecretStore();
        var encrypted = new InMemoryEncryptedStore();
        using var net = new FakeNetworkMonitor(connected: true);
        var lifecycle = new FakeLifecycleService();

        using (var vm = new BudgetViewModel(settings, secrets, encrypted, net, lifecycle, startTimerImmediately: false))
        {
            Assert.False(vm.FloatingWidgetEnabled);
            Assert.False(vm.FloatingWidgetDockedToTaskbar);

            // Enabling taskbar docking automatically enables the progress bar widget.
            vm.FloatingWidgetDockedToTaskbar = true;
            Assert.True(vm.FloatingWidgetEnabled);

            vm.FloatingWidgetTaskbarLocked = true;
            vm.TaskbarWidgetLayout = TaskbarWidgetLayoutMode.CompactStack;
            vm.DockedWidgetStyle = DockedWidgetVisualStyle.SmokedGlassPill;
        }

        // Reload from settings store and verify persistence
        using (var reloaded = new BudgetViewModel(settings, secrets, encrypted, net, lifecycle, startTimerImmediately: false))
        {
            Assert.True(reloaded.FloatingWidgetEnabled);
            Assert.True(reloaded.FloatingWidgetDockedToTaskbar);
            Assert.True(reloaded.FloatingWidgetTaskbarLocked);
            Assert.Equal(TaskbarWidgetLayoutMode.CompactStack, reloaded.TaskbarWidgetLayout);
            Assert.Equal(DockedWidgetVisualStyle.SmokedGlassPill, reloaded.DockedWidgetStyle);
        }
    }

    [Fact]
    public void BudgetViewModel_IsLiteLLMActiveGatesFloatingRowOnConfiguredCredentialsOrDevMode()
    {
        var settings = new InMemorySettingsStore();
        var secrets = new InMemorySecretStore();
        var encrypted = new InMemoryEncryptedStore();
        using var net = new FakeNetworkMonitor(connected: true);
        var lifecycle = new FakeLifecycleService();

        using var vm = new BudgetViewModel(settings, secrets, encrypted, net, lifecycle, startTimerImmediately: false);

        // Enabled by default, but neither URL nor secret is configured.
        Assert.True(vm.LiteLLMEnabled);
        Assert.False(vm.IsLiteLLMConfigured);
        Assert.False(vm.IsLiteLLMActive);
        Assert.Null(vm.GetLiteLLMFloatingRow());

        // URL alone is not configured.
        vm.EndpointUrl = "https://proxy.example.com";
        Assert.False(vm.IsLiteLLMConfigured);
        Assert.False(vm.IsLiteLLMActive);
        Assert.Null(vm.GetLiteLLMFloatingRow());

        // Saving secret + notifying credentials activates LiteLLM and exposes floating row.
        var activeChanged = false;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BudgetViewModel.IsLiteLLMActive)) activeChanged = true;
        };
        secrets.Save("sk-test-123");
        vm.NotifyCredentialsChanged();
        Assert.True(activeChanged);
        Assert.True(vm.IsLiteLLMConfigured);
        Assert.True(vm.IsLiteLLMActive);
        Assert.NotNull(vm.GetLiteLLMFloatingRow());

        // Disabling LiteLLM turns IsLiteLLMActive off even when configured.
        vm.LiteLLMEnabled = false;
        Assert.True(vm.IsLiteLLMConfigured);
        Assert.False(vm.IsLiteLLMActive);
        Assert.Null(vm.GetLiteLLMFloatingRow());

        // Dev Mode counts as configured when enabled.
        secrets.Delete();
        vm.EndpointUrl = "";
        vm.LiteLLMEnabled = true;
        vm.NotifyCredentialsChanged();
        Assert.False(vm.IsLiteLLMConfigured);
        Assert.False(vm.IsLiteLLMActive);

        vm.DevMode.IsEnabled = true;
        Assert.True(vm.IsLiteLLMConfigured);
        Assert.True(vm.IsLiteLLMActive);
        Assert.NotNull(vm.GetLiteLLMFloatingRow());
    }
}
