using System.ComponentModel;
using System.Drawing;
using System.Windows;
using System.Windows.Threading;
using LLMBudgetTracker.App.Views;
using LLMBudgetTracker.Core.Services;
using LLMBudgetTracker.Core.ViewModels;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace LLMBudgetTracker.App.Services;

/// <summary>
/// Manages the Windows System Tray NotifyIcon, custom Fluent hover tooltip popup,
/// tray-anchored PopoverWindow, DashboardWindow, SettingsWindow, and optional FloatingWidgetWindow.
/// </summary>
public sealed class TrayController : IDisposable
{
    private const int HoverLeaveThresholdPx = 5;

    private readonly BudgetViewModel _viewModel;
    private readonly UpdateViewModel _updateViewModel;
    private readonly ISettingsStore _settings;
    private readonly ISecretStore _secrets;
    private readonly IAutoStartService _autoStart;
    private readonly IClipboardService _clipboard;
    private readonly IAppLifecycleService _lifecycle;

    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ContextMenuStrip _contextMenu;
    private readonly Forms.ToolStripMenuItem _floatingWidgetMenuItem;
    private readonly DispatcherTimer _tooltipHoverTimer;
    private readonly DispatcherTimer _tooltipLeaveTimer;

    private Icon? _currentIcon;
    private System.Drawing.Point _lastTrayHoverPoint;

    private TrayTooltipWindow? _trayTooltipWindow;
    private PopoverWindow? _popoverWindow;
    private DashboardWindow? _dashboardWindow;
    private SettingsWindow? _settingsWindow;
    private FloatingWidgetWindow? _floatingWidget;

    public TrayController(
        BudgetViewModel viewModel,
        UpdateViewModel updateViewModel,
        ISettingsStore settings,
        ISecretStore secrets,
        IAutoStartService autoStart,
        IClipboardService clipboard,
        IAppLifecycleService lifecycle)
    {
        _viewModel = viewModel;
        _updateViewModel = updateViewModel;
        _settings = settings;
        _secrets = secrets;
        _autoStart = autoStart;
        _clipboard = clipboard;
        _lifecycle = lifecycle;

        _contextMenu = new Forms.ContextMenuStrip();
        _contextMenu.Opening += (_, _) => RunOnUi(HideTrayTooltip);
        _contextMenu.Items.Add("Open Overview", null, (_, _) => RunOnUi(TogglePopover));
        _contextMenu.Items.Add("Open Dashboard", null, (_, _) => RunOnUi(ShowDashboard));
        _floatingWidgetMenuItem = new Forms.ToolStripMenuItem("Show Floating Mini Widget")
        {
            CheckOnClick = true,
            Checked = _viewModel.FloatingWidgetEnabled
        };
        _floatingWidgetMenuItem.Click += (_, _) =>
        {
            RunOnUi(() => _viewModel.FloatingWidgetEnabled = _floatingWidgetMenuItem.Checked);
        };
        _contextMenu.Items.Add(_floatingWidgetMenuItem);
        _contextMenu.Items.Add(new Forms.ToolStripSeparator());
        _contextMenu.Items.Add("Refresh Now", null, (_, _) => _ = _viewModel.RefreshAsync());
        _contextMenu.Items.Add("Settings...", null, (_, _) => RunOnUi(ShowSettings));
        _contextMenu.Items.Add(new Forms.ToolStripSeparator());
        _contextMenu.Items.Add("Quit App", null, (_, _) => _lifecycle.Shutdown());

        _notifyIcon = new Forms.NotifyIcon
        {
            ContextMenuStrip = _contextMenu,
            Text = string.Empty,
            Visible = true
        };
        _notifyIcon.MouseClick += OnNotifyIconMouseClick;
        _notifyIcon.MouseDown += OnNotifyIconMouseDown;
        _notifyIcon.MouseMove += OnNotifyIconMouseMove;

        _tooltipHoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _tooltipHoverTimer.Tick += OnTooltipHoverTimerTick;

        _tooltipLeaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        _tooltipLeaveTimer.Tick += OnTooltipLeaveTimerTick;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        UpdateTrayVisuals();
        SyncFloatingWidget();
    }

    private void OnNotifyIconMouseDown(object? sender, Forms.MouseEventArgs e)
    {
        RunOnUi(HideTrayTooltip);
    }

    private void OnNotifyIconMouseClick(object? sender, Forms.MouseEventArgs e)
    {
        RunOnUi(HideTrayTooltip);
        if (e.Button == Forms.MouseButtons.Left)
        {
            RunOnUi(TogglePopover);
        }
    }

    private void OnNotifyIconMouseMove(object? sender, Forms.MouseEventArgs e)
    {
        var cursorPos = Forms.Control.MousePosition;
        RunOnUi(() =>
        {
            if (_popoverWindow is { IsVisible: true } || _contextMenu.Visible)
            {
                HideTrayTooltip();
                return;
            }

            _lastTrayHoverPoint = cursorPos;

            if (_trayTooltipWindow is { IsVisible: true })
            {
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
        });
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
        _trayTooltipWindow ??= new TrayTooltipWindow();
        _trayTooltipWindow.UpdateContent(_viewModel.MenuBarTooltipTitle, _viewModel.MenuBarTooltipBody);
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
            nameof(BudgetViewModel.ShowRemaining))
        {
            RunOnUi(UpdateTrayVisuals);
        }

        if (e.PropertyName is
            nameof(BudgetViewModel.MenuBarTooltip) or
            nameof(BudgetViewModel.MenuBarTooltipBody))
        {
            RunOnUi(() =>
            {
                if (_trayTooltipWindow is { IsVisible: true })
                {
                    _trayTooltipWindow.UpdateContent(_viewModel.MenuBarTooltipTitle, _viewModel.MenuBarTooltipBody);
                    _trayTooltipWindow.ShowNearScreenPoint(_lastTrayHoverPoint);
                }
            });
        }

        if (e.PropertyName == nameof(BudgetViewModel.FloatingWidgetEnabled))
        {
            RunOnUi(() =>
            {
                _floatingWidgetMenuItem.Checked = _viewModel.FloatingWidgetEnabled;
                SyncFloatingWidget();
            });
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

    private void UpdateTrayVisuals()
    {
        var newIcon = TrayIconRenderer.CreateTrayIcon(
            _viewModel.IconStyle,
            _viewModel.LinePosition,
            _viewModel.TrayDisplayState);

        var oldIcon = _currentIcon;
        _currentIcon = newIcon;
        _notifyIcon.Icon = newIcon;
        _notifyIcon.Text = string.Empty;
        oldIcon?.Dispose();
    }

    public void TogglePopover()
    {
        HideTrayTooltip();
        if (_popoverWindow is { IsVisible: true })
        {
            _popoverWindow.Hide();
            return;
        }

        ShowPopover();
    }

    public void ShowPopover()
    {
        HideTrayTooltip();
        _updateViewModel.Reevaluate();

        if (_popoverWindow is null)
        {
            _popoverWindow = new PopoverWindow(
                _viewModel,
                _updateViewModel,
                _settings,
                _autoStart,
                openSettings: ShowSettings,
                openDashboard: ShowDashboard,
                quitApp: () => _lifecycle.Shutdown());
        }

        _popoverWindow.RefreshDisplay();
        _popoverWindow.Show();
        _popoverWindow.UpdateLayout();
        WindowBoundsPersistence.PositionNearTaskbar(_popoverWindow);
        _popoverWindow.Activate();
    }

    public void ShowDashboard()
    {
        HideTrayTooltip();
        _popoverWindow?.Hide();

        if (_dashboardWindow is null || !_dashboardWindow.IsLoaded)
        {
            _dashboardWindow = new DashboardWindow(_viewModel, _settings);
            _dashboardWindow.Closed += (_, _) => _dashboardWindow = null;
            _dashboardWindow.Show();
        }
        else
        {
            if (_dashboardWindow.WindowState == WindowState.Minimized)
            {
                _dashboardWindow.WindowState = WindowState.Normal;
            }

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
                _floatingWidget = new FloatingWidgetWindow(_viewModel, _settings, openPopover: ShowPopover);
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
        _tooltipHoverTimer.Stop();
        _tooltipLeaveTimer.Stop();
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;

        _trayTooltipWindow?.Close();
        _popoverWindow?.Close();
        _dashboardWindow?.Close();
        _settingsWindow?.Close();
        _floatingWidget?.Close();

        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _contextMenu.Dispose();
        _currentIcon?.Dispose();
    }
}
