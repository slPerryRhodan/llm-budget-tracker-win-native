using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using LLMBudgetTracker.App.Views;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;
using LLMBudgetTracker.Core.ViewModels;
using ContextMenu = System.Windows.Controls.ContextMenu;
using Forms = System.Windows.Forms;

namespace LLMBudgetTracker.App.Services;

/// <summary>
/// Manages the permanent Windows System Tray NotifyIcon, shared Fluent WPF context menu,
/// custom Fluent hover tooltip, tray-anchored PopoverWindow, DashboardWindow, SettingsWindow,
/// and FloatingWidgetWindow.
/// </summary>
public sealed class TrayController : IDisposable
{
    private const int HoverLeaveThresholdPx = 5;
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const uint SwpNoZOrder = 0x0004;

    private readonly BudgetViewModel _viewModel;
    private readonly AntigravityViewModel _antigravityViewModel;
    private readonly UpdateViewModel _updateViewModel;
    private readonly ISettingsStore _settings;
    private readonly ISecretStore _secrets;
    private readonly IAutoStartService _autoStart;
    private readonly IClipboardService _clipboard;
    private readonly IAppLifecycleService _lifecycle;
    private readonly WindowsNotificationService _notificationService;

    private readonly Icon _appIcon;
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly DispatcherTimer _tooltipHoverTimer;
    private readonly DispatcherTimer _tooltipLeaveTimer;

    private string _tooltipTitle = BudgetViewModel.AppTitle;
    private string _tooltipBody = string.Empty;
    private System.Drawing.Point _lastTrayHoverPoint;
    private bool _tooltipUpdatePending;
    private bool _disposed;

    private Window? _trayMenuHostWindow;
    private ContextMenu? _activeTrayContextMenu;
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

        _tooltipHoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _tooltipHoverTimer.Tick += OnTooltipHoverTimerTick;

        _tooltipLeaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        _tooltipLeaveTimer.Tick += OnTooltipLeaveTimerTick;

        _appIcon = LoadAppTrayIcon();
        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _appIcon,
            Text = string.Empty,
            Visible = true
        };
        AttachNotifyIconHandlers();

        _notificationService.AttachIconProvider(() => _notifyIcon);

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _antigravityViewModel.PropertyChanged += OnAntigravityPropertyChanged;

        UpdateTooltipContent();
        SyncFloatingWidget();
    }

    private bool IsTrayContextMenuOpen => _activeTrayContextMenu is { IsOpen: true };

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

    private void AttachNotifyIconHandlers()
    {
        _notifyIcon.MouseDown += (_, _) => RunOnUi(HideTrayTooltip);
        _notifyIcon.MouseClick += (_, e) =>
        {
            RunOnUi(HideTrayTooltip);
            if (e.Button == Forms.MouseButtons.Left)
            {
                RunOnUi(() =>
                {
                    CloseTrayContextMenu();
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
        _notifyIcon.MouseUp += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Right)
            {
                var cursorPos = Forms.Control.MousePosition;
                RunOnUi(() => ShowTrayContextMenu(cursorPos));
            }
        };
        _notifyIcon.MouseMove += (_, _) =>
        {
            var cursorPos = Forms.Control.MousePosition;
            RunOnUi(() => HandleTrayHover(cursorPos));
        };
    }

    private Window EnsureTrayMenuHostWindow()
    {
        if (_trayMenuHostWindow is not null)
        {
            return _trayMenuHostWindow;
        }

        var host = new Window
        {
            Width = 1,
            Height = 1,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            AllowsTransparency = true,
            Background = System.Windows.Media.Brushes.Transparent,
            Topmost = true,
            ShowActivated = true
        };
        host.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(host).Handle;
            if (hwnd != IntPtr.Zero)
            {
                var exStyle = GetWindowLong(hwnd, GwlExStyle);
                _ = SetWindowLong(hwnd, GwlExStyle, exStyle | WsExToolWindow);
            }
        };
        host.Deactivated += (_, _) =>
        {
            if (_activeTrayContextMenu is { IsOpen: true } menu)
            {
                menu.IsOpen = false;
            }
        };

        _trayMenuHostWindow = host;
        return host;
    }

    private void ShowTrayContextMenu(System.Drawing.Point cursorPosPx)
    {
        if (_disposed) return;

        HideTrayTooltip();
        CloseTrayContextMenu();

        var host = EnsureTrayMenuHostWindow();
        if (!host.IsVisible)
        {
            host.Show();
        }

        var hwnd = new WindowInteropHelper(host).Handle;
        if (hwnd != IntPtr.Zero)
        {
            // Place the invisible 1x1 owner window at the exact physical cursor point so WPF
            // renders the Fluent ContextMenu on the clicked monitor at that monitor's DPI,
            // and take foreground focus so clicking outside or pressing Esc dismisses it cleanly.
            _ = SetWindowPos(hwnd, IntPtr.Zero, cursorPosPx.X, cursorPosPx.Y, 1, 1, SwpNoZOrder);
            _ = SetForegroundWindow(hwnd);
        }

        var menu = AppContextMenuFactory.Create(
            _viewModel,
            openOverview: () => TogglePopover(),
            openDashboard: () => ShowDashboard(),
            refreshNow: () => _ = _viewModel.RefreshAllAsync(),
            openSettings: ShowSettings,
            quitApp: () => _lifecycle.Shutdown());

        menu.PlacementTarget = host;
        menu.Placement = PlacementMode.MousePoint;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeTrayContextMenu, menu))
            {
                _activeTrayContextMenu = null;
            }

            if (_trayMenuHostWindow is { IsVisible: true } owner && !_disposed)
            {
                owner.Hide();
            }
        };

        _activeTrayContextMenu = menu;
        menu.IsOpen = true;
    }

    private void CloseTrayContextMenu()
    {
        if (_activeTrayContextMenu is { IsOpen: true } menu)
        {
            menu.IsOpen = false;
        }
    }

    private void HandleTrayHover(System.Drawing.Point cursorPos)
    {
        if (_popoverWindow is { IsVisible: true } || IsTrayContextMenuOpen)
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
    }

    private void OnTooltipHoverTimerTick(object? sender, EventArgs e)
    {
        _tooltipHoverTimer.Stop();

        if (_popoverWindow is { IsVisible: true } || IsTrayContextMenuOpen)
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
            IsTrayContextMenuOpen ||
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
        _trayTooltipWindow.UpdateContent(_tooltipTitle, _tooltipBody);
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

    private void ScheduleTooltipUpdate()
    {
        if (_tooltipUpdatePending)
        {
            return;
        }

        _tooltipUpdatePending = true;
        RunOnUi(() =>
        {
            _tooltipUpdatePending = false;
            if (_disposed) return;

            UpdateTooltipContent();
            if (_trayTooltipWindow is { IsVisible: true })
            {
                ShowTrayTooltip();
            }
        });
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is
            nameof(BudgetViewModel.MenuBarTooltip) or
            nameof(BudgetViewModel.MenuBarTooltipBody) or
            nameof(BudgetViewModel.DisplayMode) or
            nameof(BudgetViewModel.PacingStatus) or
            nameof(BudgetViewModel.AppState) or
            nameof(BudgetViewModel.ShowRemaining) or
            nameof(BudgetViewModel.LiteLLMEnabled) or
            nameof(BudgetViewModel.IsLiteLLMActive) or
            nameof(BudgetViewModel.EndpointUrl))
        {
            ScheduleTooltipUpdate();
        }

        if (e.PropertyName == nameof(BudgetViewModel.FloatingWidgetEnabled))
        {
            RunOnUi(() =>
            {
                if (_disposed) return;
                SyncFloatingWidget();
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
            nameof(AntigravityViewModel.AppState))
        {
            ScheduleTooltipUpdate();
        }
    }

    private void UpdateTooltipContent()
    {
        _tooltipTitle = BudgetViewModel.AppTitle;

        var sections = new List<string>();
        if (_viewModel.IsLiteLLMActive)
        {
            sections.Add($"LiteLLM\n{_viewModel.MenuBarTooltipBody}");
        }

        if (_antigravityViewModel.IsActive)
        {
            sections.Add($"Antigravity / Gemini\n{_antigravityViewModel.BuildTooltipBody(null, _viewModel.ShowRemaining)}");
        }

        _tooltipBody = sections.Count > 0
            ? string.Join("\n\n", sections)
            : "No providers configured yet.\nClick to open Settings and connect LiteLLM or Antigravity.";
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

        CloseTrayContextMenu();
        _trayMenuHostWindow?.Close();
        _trayTooltipWindow?.Close();
        _popoverWindow?.Close();
        _dashboardWindow?.Close();
        _settingsWindow?.Close();
        _floatingWidget?.Close();

        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _appIcon.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
