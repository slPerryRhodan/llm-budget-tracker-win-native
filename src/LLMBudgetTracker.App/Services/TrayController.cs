using System.ComponentModel;
using System.Drawing;
using System.Windows;
using System.Windows.Threading;
using LLMBudgetTracker.App.Views;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;
using LLMBudgetTracker.Core.ViewModels;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace LLMBudgetTracker.App.Services;

/// <summary>
/// Manages one or more Windows System Tray NotifyIcons (per enabled provider and optional
/// extra Antigravity metric icons), custom Fluent hover tooltips, tray-anchored PopoverWindow,
/// DashboardWindow, SettingsWindow, and the unified FloatingWidgetWindow.
/// </summary>
public sealed class TrayController : IDisposable
{
    private const int HoverLeaveThresholdPx = 5;
    private const string AppSlotKey = "app";

    private sealed class TraySlot : IDisposable
    {
        public string SlotKey { get; }
        public ProviderKind Provider { get; set; }
        public string TooltipTitle { get; set; } = "";
        public string TooltipBody { get; set; } = "";
        public Forms.NotifyIcon NotifyIcon { get; }
        public Icon? CurrentIcon { get; set; }

        public TraySlot(string slotKey, ProviderKind provider, Forms.ContextMenuStrip contextMenu)
        {
            SlotKey = slotKey;
            Provider = provider;
            NotifyIcon = new Forms.NotifyIcon
            {
                ContextMenuStrip = contextMenu,
                Text = string.Empty,
                Visible = true
            };
        }

        public void Dispose()
        {
            NotifyIcon.Visible = false;
            NotifyIcon.Dispose();
            CurrentIcon?.Dispose();
            CurrentIcon = null;
        }
    }

    private sealed record DesiredSlot(
        string SlotKey,
        ProviderKind Provider,
        string BadgeText,
        TrayDisplayState DisplayState,
        string TooltipTitle,
        string TooltipBody);

    private readonly BudgetViewModel _viewModel;
    private readonly AntigravityViewModel _antigravityViewModel;
    private readonly UpdateViewModel _updateViewModel;
    private readonly ISettingsStore _settings;
    private readonly ISecretStore _secrets;
    private readonly IAutoStartService _autoStart;
    private readonly IClipboardService _clipboard;
    private readonly IAppLifecycleService _lifecycle;
    private readonly WindowsNotificationService _notificationService;

    private readonly Forms.ContextMenuStrip _contextMenu;
    private readonly Forms.ToolStripMenuItem _providerTrayIconsMenuItem;
    private readonly Forms.ToolStripMenuItem _floatingWidgetMenuItem;
    private readonly Forms.ToolStripMenuItem _dockWidgetMenuItem;
    private readonly Icon _appIcon;
    private readonly TraySlot _appSlot;
    private readonly Dictionary<string, TraySlot> _slots = new(StringComparer.Ordinal);
    private readonly DispatcherTimer _tooltipHoverTimer;
    private readonly DispatcherTimer _tooltipLeaveTimer;

    private System.Drawing.Point _lastTrayHoverPoint;
    private string? _hoveredSlotKey;
    private bool _trayUpdatePending;
    private bool _tooltipRefreshPending;
    private bool _disposed;

    private TrayTooltipWindow? _trayTooltipWindow;
    private PopoverWindow? _popoverWindow;
    private DashboardWindow? _dashboardWindow;
    private SettingsWindow? _settingsWindow;
    private FloatingWidgetWindow? _floatingWidget;

    public TrayController(
        BudgetViewModel viewModel,
        AntigravityViewModel antigravityViewModel,
        UpdateViewModel updateViewModel,
        ISettingsStore settings,
        ISecretStore secrets,
        IAutoStartService autoStart,
        IClipboardService clipboard,
        IAppLifecycleService lifecycle,
        WindowsNotificationService notificationService)
    {
        _viewModel = viewModel;
        _antigravityViewModel = antigravityViewModel;
        _updateViewModel = updateViewModel;
        _settings = settings;
        _secrets = secrets;
        _autoStart = autoStart;
        _clipboard = clipboard;
        _lifecycle = lifecycle;
        _notificationService = notificationService;

        _contextMenu = new Forms.ContextMenuStrip();
        _contextMenu.Opening += (_, _) => RunOnUi(HideTrayTooltip);
        _contextMenu.Items.Add("Open Overview", null, (_, _) => RunOnUi(() => TogglePopover()));
        _contextMenu.Items.Add("Open Dashboard", null, (_, _) => RunOnUi(() => ShowDashboard()));
        _providerTrayIconsMenuItem = new Forms.ToolStripMenuItem("Show Provider Tray Icons")
        {
            CheckOnClick = true,
            Checked = _viewModel.ShowProviderTrayIcons
        };
        _providerTrayIconsMenuItem.Click += (_, _) =>
        {
            RunOnUi(() => _viewModel.ShowProviderTrayIcons = _providerTrayIconsMenuItem.Checked);
        };
        _contextMenu.Items.Add(_providerTrayIconsMenuItem);

        _floatingWidgetMenuItem = new Forms.ToolStripMenuItem("Show Progress Bar Widget")
        {
            CheckOnClick = true,
            Checked = _viewModel.FloatingWidgetEnabled
        };
        _floatingWidgetMenuItem.Click += (_, _) =>
        {
            RunOnUi(() => _viewModel.FloatingWidgetEnabled = _floatingWidgetMenuItem.Checked);
        };
        _contextMenu.Items.Add(_floatingWidgetMenuItem);

        _dockWidgetMenuItem = new Forms.ToolStripMenuItem("Dock Widget to Taskbar")
        {
            CheckOnClick = true,
            Checked = _viewModel.FloatingWidgetDockedToTaskbar
        };
        _dockWidgetMenuItem.Click += (_, _) =>
        {
            RunOnUi(() => _viewModel.FloatingWidgetDockedToTaskbar = _dockWidgetMenuItem.Checked);
        };
        _contextMenu.Items.Add(_dockWidgetMenuItem);
        _contextMenu.Items.Add(new Forms.ToolStripSeparator());
        _contextMenu.Items.Add("Refresh Now", null, (_, _) => _ = _viewModel.RefreshAllAsync());
        _contextMenu.Items.Add("Settings...", null, (_, _) => RunOnUi(ShowSettings));
        _contextMenu.Items.Add(new Forms.ToolStripSeparator());
        _contextMenu.Items.Add("Quit App", null, (_, _) => _lifecycle.Shutdown());

        _tooltipHoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _tooltipHoverTimer.Tick += OnTooltipHoverTimerTick;

        _tooltipLeaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        _tooltipLeaveTimer.Tick += OnTooltipLeaveTimerTick;

        _appIcon = LoadAppTrayIcon();
        _appSlot = new TraySlot(AppSlotKey, ProviderKind.LiteLLM, _contextMenu)
        {
            CurrentIcon = _appIcon
        };
        _appSlot.NotifyIcon.Icon = _appIcon;
        AttachAppSlotHandlers(_appSlot);

        _notificationService.AttachIconProvider(() => _appSlot.NotifyIcon);

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _antigravityViewModel.PropertyChanged += OnAntigravityPropertyChanged;
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        UpdateTrayVisuals();
        SyncFloatingWidget();
    }

    private static Icon LoadAppTrayIcon()
    {
        try
        {
            var streamInfo = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/AppIcon.ico"));
            if (streamInfo?.Stream is not null)
            {
                using var stream = streamInfo.Stream;
                return new Icon(stream);
            }
        }
        catch
        {
            // Fall through to executable icon / generic application icon.
        }

        try
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath))
            {
                var exeIcon = Icon.ExtractAssociatedIcon(exePath);
                if (exeIcon is not null)
                {
                    return exeIcon;
                }
            }
        }
        catch
        {
            // Fall through to generic application icon.
        }

        return (Icon)SystemIcons.Application.Clone();
    }

    private void AttachAppSlotHandlers(TraySlot slot)
    {
        slot.NotifyIcon.MouseDown += (_, _) => RunOnUi(HideTrayTooltip);
        slot.NotifyIcon.MouseClick += (_, e) =>
        {
            RunOnUi(HideTrayTooltip);
            if (e.Button == Forms.MouseButtons.Left)
            {
                RunOnUi(() =>
                {
                    if (!_viewModel.IsLiteLLMActive && !_antigravityViewModel.IsActive)
                    {
                        ShowSettings();
                    }
                    else
                    {
                        TogglePopover(targetProvider: null);
                    }
                });
            }
        };
        slot.NotifyIcon.MouseMove += (_, _) =>
        {
            var cursorPos = Forms.Control.MousePosition;
            RunOnUi(() => HandleSlotHover(AppSlotKey, cursorPos));
        };
    }

    private void AttachSlotHandlers(TraySlot slot)
    {
        slot.NotifyIcon.MouseDown += (_, _) => RunOnUi(HideTrayTooltip);
        slot.NotifyIcon.MouseClick += (_, e) =>
        {
            RunOnUi(HideTrayTooltip);
            if (e.Button == Forms.MouseButtons.Left)
            {
                RunOnUi(() => TogglePopover(slot.Provider));
            }
        };
        slot.NotifyIcon.MouseMove += (_, _) =>
        {
            var cursorPos = Forms.Control.MousePosition;
            RunOnUi(() => HandleSlotHover(slot.SlotKey, cursorPos));
        };
    }

    private void HandleSlotHover(string slotKey, System.Drawing.Point cursorPos)
    {
        if (_popoverWindow is { IsVisible: true } || _contextMenu.Visible)
        {
            HideTrayTooltip();
            return;
        }

        var changedSlot = !string.Equals(_hoveredSlotKey, slotKey, StringComparison.Ordinal);
        _hoveredSlotKey = slotKey;
        _lastTrayHoverPoint = cursorPos;

        if (_trayTooltipWindow is { IsVisible: true })
        {
            if (changedSlot)
            {
                ShowTrayTooltip();
            }

            if (!_tooltipLeaveTimer.IsEnabled)
            {
                _tooltipLeaveTimer.Start();
            }

            return;
        }

        if (!_tooltipHoverTimer.IsEnabled)
        {
            _tooltipHoverTimer.Start();
        }

        if (!_tooltipLeaveTimer.IsEnabled)
        {
            _tooltipLeaveTimer.Start();
        }
    }

    private void OnTooltipHoverTimerTick(object? sender, EventArgs e)
    {
        _tooltipHoverTimer.Stop();

        if (_popoverWindow is { IsVisible: true } || _contextMenu.Visible)
        {
            HideTrayTooltip();
            return;
        }

        if (!IsCursorAtTrayHoverAnchor())
        {
            HideTrayTooltip();
            return;
        }

        ShowTrayTooltip();
    }

    private void OnTooltipLeaveTimerTick(object? sender, EventArgs e)
    {
        if (_popoverWindow is { IsVisible: true } ||
            _contextMenu.Visible ||
            Forms.Control.MouseButtons != Forms.MouseButtons.None ||
            !IsCursorAtTrayHoverAnchor())
        {
            HideTrayTooltip();
        }
    }

    private bool IsCursorAtTrayHoverAnchor()
    {
        var pos = Forms.Control.MousePosition;
        return Math.Abs(pos.X - _lastTrayHoverPoint.X) <= HoverLeaveThresholdPx &&
               Math.Abs(pos.Y - _lastTrayHoverPoint.Y) <= HoverLeaveThresholdPx;
    }

    private void ShowTrayTooltip()
    {
        TraySlot? slot;
        if (string.Equals(_hoveredSlotKey, AppSlotKey, StringComparison.Ordinal))
        {
            slot = _appSlot;
        }
        else if (_hoveredSlotKey is not null && _slots.TryGetValue(_hoveredSlotKey, out var found))
        {
            slot = found;
        }
        else
        {
            slot = _appSlot;
        }

        _trayTooltipWindow ??= new TrayTooltipWindow();
        _trayTooltipWindow.UpdateContent(slot.TooltipTitle, slot.TooltipBody);
        _trayTooltipWindow.ShowNearScreenPoint(_lastTrayHoverPoint);

        if (!_tooltipLeaveTimer.IsEnabled)
        {
            _tooltipLeaveTimer.Start();
        }
    }

    private void HideTrayTooltip()
    {
        _tooltipHoverTimer.Stop();
        _tooltipLeaveTimer.Stop();
        if (_trayTooltipWindow is { IsVisible: true })
        {
            _trayTooltipWindow.Hide();
        }
    }

    private void ScheduleTrayUpdate(bool refreshTooltip = false)
    {
        if (refreshTooltip)
        {
            _tooltipRefreshPending = true;
        }

        if (_trayUpdatePending)
        {
            return;
        }

        _trayUpdatePending = true;
        RunOnUi(() =>
        {
            _trayUpdatePending = false;
            var shouldRefreshTooltip = _tooltipRefreshPending;
            _tooltipRefreshPending = false;
            if (_disposed) return;

            _providerTrayIconsMenuItem.Checked = _viewModel.ShowProviderTrayIcons;
            UpdateTrayVisuals();
            if (shouldRefreshTooltip && _trayTooltipWindow is { IsVisible: true })
            {
                ShowTrayTooltip();
            }
        });
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is
            nameof(BudgetViewModel.TrayDisplayState) or
            nameof(BudgetViewModel.BudgetPercentage) or
            nameof(BudgetViewModel.MenuBarText) or
            nameof(BudgetViewModel.IconStyle) or
            nameof(BudgetViewModel.LinePosition) or
            nameof(BudgetViewModel.DisplayMode) or
            nameof(BudgetViewModel.PacingStatus) or
            nameof(BudgetViewModel.AppState) or
            nameof(BudgetViewModel.ShowRemaining) or
            nameof(BudgetViewModel.LiteLLMEnabled) or
            nameof(BudgetViewModel.IsLiteLLMActive) or
            nameof(BudgetViewModel.EndpointUrl) or
            nameof(BudgetViewModel.HideSystemTrayIcons) or
            nameof(BudgetViewModel.ShowProviderTrayIcons))
        {
            ScheduleTrayUpdate();
        }

        if (e.PropertyName is
            nameof(BudgetViewModel.MenuBarTooltip) or
            nameof(BudgetViewModel.MenuBarTooltipBody))
        {
            ScheduleTrayUpdate(refreshTooltip: true);
        }

        if (e.PropertyName == nameof(BudgetViewModel.FloatingWidgetEnabled))
        {
            RunOnUi(() =>
            {
                if (_disposed) return;
                _floatingWidgetMenuItem.Checked = _viewModel.FloatingWidgetEnabled;
                SyncFloatingWidget();
                ScheduleTrayUpdate();
            });
        }

        if (e.PropertyName == nameof(BudgetViewModel.FloatingWidgetDockedToTaskbar))
        {
            RunOnUi(() =>
            {
                if (_disposed) return;
                _dockWidgetMenuItem.Checked = _viewModel.FloatingWidgetDockedToTaskbar;
            });
        }
    }

    private void OnAntigravityPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is
            nameof(AntigravityViewModel.IsEnabled) or
            nameof(AntigravityViewModel.IsActive) or
            nameof(AntigravityViewModel.ResolvedCliPath) or
            nameof(AntigravityViewModel.Snapshot) or
            nameof(AntigravityViewModel.PacingByBucket) or
            nameof(AntigravityViewModel.AppState) or
            nameof(AntigravityViewModel.TrayMode) or
            nameof(AntigravityViewModel.PinnedBucketId) or
            nameof(AntigravityViewModel.ExtraTrayBuckets))
        {
            ScheduleTrayUpdate(refreshTooltip: true);
        }
    }

    private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General)
        {
            RunOnUi(UpdateTrayVisuals);
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        RunOnUi(UpdateTrayVisuals);
    }

    private IReadOnlyList<DesiredSlot> ComputeDesiredSlots()
    {
        var list = new List<DesiredSlot>();
        var liteActive = _viewModel.IsLiteLLMActive;
        var agActive = _antigravityViewModel.IsActive;

        // Show subtle corner glyphs whenever more than one provider tray icon is active,
        // or when Antigravity is explicitly pinned / split per metric.
        var multiIcon = (liteActive && agActive) ||
                        (agActive && _antigravityViewModel.TrayMode == AntigravityTrayMode.SeparateIconPerMetric && _antigravityViewModel.ExtraTrayBuckets.Count > 1);

        if (liteActive)
        {
            list.Add(new DesiredSlot(
                SlotKey: "litellm",
                Provider: ProviderKind.LiteLLM,
                BadgeText: multiIcon ? "$" : "",
                DisplayState: _viewModel.TrayDisplayState,
                TooltipTitle: _viewModel.MenuBarTooltipTitle,
                TooltipBody: _viewModel.MenuBarTooltipBody));
        }

        if (agActive)
        {
            var agSlots = _antigravityViewModel.GetTraySlots(
                showRemaining: _viewModel.ShowRemaining,
                includeBadge: multiIcon || _antigravityViewModel.TrayMode != AntigravityTrayMode.SingleAutoMostConstrained);

            foreach (var ag in agSlots)
            {
                list.Add(new DesiredSlot(
                    SlotKey: ag.SlotKey,
                    Provider: ProviderKind.Antigravity,
                    BadgeText: ag.BadgeText,
                    DisplayState: ag.DisplayState,
                    TooltipTitle: ag.TooltipTitle,
                    TooltipBody: ag.TooltipBody));
            }
        }

        return list;
    }

    private void UpdateAppSlotTooltip()
    {
        _appSlot.TooltipTitle = BudgetViewModel.AppTitle;

        var sections = new List<string>();
        if (_viewModel.IsLiteLLMActive)
        {
            sections.Add($"LiteLLM\n{_viewModel.MenuBarTooltipBody}");
        }

        if (_antigravityViewModel.IsActive)
        {
            sections.Add($"Antigravity / Gemini\n{_antigravityViewModel.BuildTooltipBody(null, _viewModel.ShowRemaining)}");
        }

        _appSlot.TooltipBody = sections.Count > 0
            ? string.Join("\n\n", sections)
            : "No providers configured yet.\nClick to open Settings and connect LiteLLM or Antigravity.";
    }

    private void UpdateTrayVisuals()
    {
        UpdateAppSlotTooltip();

        // Hide provider metric tray icons when opted out; the permanent App Tray Icon always stays visible.
        if (_viewModel.HideSystemTrayIcons)
        {
            foreach (var slot in _slots.Values)
            {
                slot.Dispose();
            }

            _slots.Clear();
            if (!string.Equals(_hoveredSlotKey, AppSlotKey, StringComparison.Ordinal))
            {
                _hoveredSlotKey = null;
                HideTrayTooltip();
            }

            return;
        }

        var desired = ComputeDesiredSlots();
        var desiredKeys = desired.Select(d => d.SlotKey).ToHashSet(StringComparer.Ordinal);

        // Dispose obsolete slots
        foreach (var staleKey in _slots.Keys.Where(k => !desiredKeys.Contains(k)).ToList())
        {
            _slots[staleKey].Dispose();
            _slots.Remove(staleKey);
            if (_hoveredSlotKey == staleKey)
            {
                _hoveredSlotKey = null;
                HideTrayTooltip();
            }
        }

        foreach (var item in desired)
        {
            if (!_slots.TryGetValue(item.SlotKey, out var slot))
            {
                slot = new TraySlot(item.SlotKey, item.Provider, _contextMenu);
                AttachSlotHandlers(slot);
                _slots[item.SlotKey] = slot;
            }

            slot.Provider = item.Provider;
            slot.TooltipTitle = item.TooltipTitle;
            slot.TooltipBody = item.TooltipBody;

            var newIcon = TrayIconRenderer.CreateTrayIcon(
                _viewModel.IconStyle,
                _viewModel.LinePosition,
                item.DisplayState,
                badgeText: string.IsNullOrEmpty(item.BadgeText) ? null : item.BadgeText);

            var oldIcon = slot.CurrentIcon;
            slot.CurrentIcon = newIcon;
            slot.NotifyIcon.Icon = newIcon;
            slot.NotifyIcon.Text = string.Empty;
            oldIcon?.Dispose();
        }
    }

    public void TogglePopover(ProviderKind? targetProvider = null, Rect? anchorDip = null)
    {
        HideTrayTooltip();
        if (_popoverWindow is { IsVisible: true })
        {
            if (targetProvider is not null && _viewModel.ActiveProviderTab != targetProvider.Value)
            {
                _viewModel.ActiveProviderTab = targetProvider.Value;
                _popoverWindow.RefreshDisplay();
                _popoverWindow.Activate();
                return;
            }

            _popoverWindow.Hide();
            return;
        }

        ShowPopover(targetProvider, anchorDip);
    }

    public void ShowPopover(ProviderKind? targetProvider = null, Rect? anchorDip = null)
    {
        HideTrayTooltip();
        _updateViewModel.Reevaluate();

        if (targetProvider is not null)
        {
            _viewModel.ActiveProviderTab = targetProvider.Value;
        }
        else if (_viewModel.ActiveProviderTab == ProviderKind.LiteLLM && !_viewModel.IsLiteLLMActive && _antigravityViewModel.IsActive)
        {
            _viewModel.ActiveProviderTab = ProviderKind.Antigravity;
        }
        else if (_viewModel.ActiveProviderTab == ProviderKind.Antigravity && !_antigravityViewModel.IsActive && _viewModel.IsLiteLLMActive)
        {
            _viewModel.ActiveProviderTab = ProviderKind.LiteLLM;
        }

        if (_popoverWindow is null)
        {
            _popoverWindow = new PopoverWindow(
                _viewModel,
                _antigravityViewModel,
                _updateViewModel,
                _settings,
                _autoStart,
                openSettings: ShowSettings,
                openDashboard: provider => ShowDashboard(provider),
                quitApp: () => _lifecycle.Shutdown());
        }

        _popoverWindow.RefreshDisplay();
        _popoverWindow.Show();
        _popoverWindow.UpdateLayout();
        if (anchorDip is Rect rect)
        {
            WindowBoundsPersistence.PositionNearRect(_popoverWindow, rect);
        }
        else
        {
            WindowBoundsPersistence.PositionNearTaskbar(_popoverWindow);
        }

        _popoverWindow.Activate();
    }

    public void ShowDashboard(ProviderKind? targetProvider = null)
    {
        HideTrayTooltip();
        _popoverWindow?.Hide();

        if (targetProvider is not null)
        {
            _viewModel.ActiveProviderTab = targetProvider.Value;
        }
        else if (_viewModel.ActiveProviderTab == ProviderKind.LiteLLM && !_viewModel.IsLiteLLMActive && _antigravityViewModel.IsActive)
        {
            _viewModel.ActiveProviderTab = ProviderKind.Antigravity;
        }
        else if (_viewModel.ActiveProviderTab == ProviderKind.Antigravity && !_antigravityViewModel.IsActive && _viewModel.IsLiteLLMActive)
        {
            _viewModel.ActiveProviderTab = ProviderKind.LiteLLM;
        }

        if (_dashboardWindow is null || !_dashboardWindow.IsLoaded)
        {
            _dashboardWindow = new DashboardWindow(_viewModel, _antigravityViewModel, _settings);
            _dashboardWindow.Closed += (_, _) => _dashboardWindow = null;
            _dashboardWindow.Show();
        }
        else
        {
            if (_dashboardWindow.WindowState == WindowState.Minimized)
            {
                _dashboardWindow.WindowState = WindowState.Normal;
            }

            _dashboardWindow.SelectProvider(_viewModel.ActiveProviderTab);
            _dashboardWindow.Show();
        }

        _dashboardWindow.Activate();
    }

    public void ShowSettings()
    {
        HideTrayTooltip();
        _popoverWindow?.Hide();

        if (_settingsWindow is null || !_settingsWindow.IsLoaded)
        {
            _settingsWindow = new SettingsWindow(
                _viewModel,
                _antigravityViewModel,
                _updateViewModel,
                _settings,
                _secrets,
                _autoStart,
                _clipboard);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }
        else
        {
            if (_settingsWindow.WindowState == WindowState.Minimized)
            {
                _settingsWindow.WindowState = WindowState.Normal;
            }

            _settingsWindow.Show();
        }

        _settingsWindow.Activate();
    }

    private void SyncFloatingWidget()
    {
        if (_viewModel.FloatingWidgetEnabled)
        {
            if (_floatingWidget is null || !_floatingWidget.IsLoaded)
            {
                _floatingWidget = new FloatingWidgetWindow(
                    _viewModel,
                    _antigravityViewModel,
                    _settings,
                    togglePopover: (provider, anchorDip) => TogglePopover(provider, anchorDip),
                    openDashboard: () => ShowDashboard(),
                    openSettings: ShowSettings,
                    refreshNow: () => _ = _viewModel.RefreshAllAsync(),
                    quitApp: () => _lifecycle.Shutdown());
                _floatingWidget.Closed += (_, _) => _floatingWidget = null;
                _floatingWidget.Show();
            }
            else if (!_floatingWidget.IsVisible)
            {
                _floatingWidget.Show();
            }
        }
        else if (_floatingWidget is not null)
        {
            _floatingWidget.Close();
            _floatingWidget = null;
        }
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.BeginInvoke(action);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _tooltipHoverTimer.Stop();
        _tooltipLeaveTimer.Stop();
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _antigravityViewModel.PropertyChanged -= OnAntigravityPropertyChanged;
        SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;

        _trayTooltipWindow?.Close();
        _popoverWindow?.Close();
        _dashboardWindow?.Close();
        _settingsWindow?.Close();
        _floatingWidget?.Close();

        foreach (var slot in _slots.Values)
        {
            slot.Dispose();
        }
        _slots.Clear();
        _appSlot.Dispose();
        _contextMenu.Dispose();
    }
}
