using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using LLMBudgetTracker.App.Services;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;
using LLMBudgetTracker.Core.ViewModels;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using MediaColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;

namespace LLMBudgetTracker.App.Views;

/// <summary>
/// Slim, luminous progress bar widget supporting both free-floating desktop mode
/// and native Windows taskbar docking (with auto empty-space placement, horizontal
/// drag repositioning, drag-to-dock / drag-to-undock, selectable multi-metric layouts,
/// and Native Taskbar Blend or Smoked Glass Pill styling).
/// </summary>
public partial class FloatingWidgetWindow : Window
{
    private const double MinHitTestOpacity = 0.008;
    private const double HoverRevealOpacity = 0.90;
    private const int DockDragThresholdPx = 6;

    private readonly BudgetViewModel _viewModel;
    private readonly AntigravityViewModel _antigravityViewModel;
    private readonly ISettingsStore _settings;
    private readonly Action<ProviderKind?, Rect?> _togglePopover;
    private readonly Action _openDashboard;
    private readonly Action _openSettings;
    private readonly Action _refreshNow;
    private readonly Action _quitApp;
    private readonly TaskbarDockController _dockController;

    private bool _isHovered;
    private bool _isContextMenuOpen;
    private int _lastRowCount = 1;
    private bool _lastDockedState;
    private FloatingWidgetLayoutMode _lastFloatingLayout;
    private bool _visualUpdatePending;
    private bool _pendingForceDockLayout;
    private bool _pendingOpacityApply;

    // Docked pointer interaction state (click vs horizontal drag vs continuous drag-off-taskbar undock)
    private bool _isPointerDownDocked;
    private bool _isDraggingDocked;
    private bool _isDraggingFloatingAfterUndock;
    private double _undockFloatWidthDip;
    private double _undockFloatHeightDip;
    private System.Drawing.Point _dockDragStartMousePx;
    private double _dockDragStartOffsetXDip;
    private double _dockDragCurrentOffsetXDip;
    private TaskbarDescriptor? _dockDragTaskbar;

    public FloatingWidgetWindow(
        BudgetViewModel viewModel,
        AntigravityViewModel antigravityViewModel,
        ISettingsStore settings,
        Action<ProviderKind?, Rect?> togglePopover,
        Action openDashboard,
        Action openSettings,
        Action refreshNow,
        Action quitApp)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _antigravityViewModel = antigravityViewModel;
        _settings = settings;
        _togglePopover = togglePopover;
        _openDashboard = openDashboard;
        _openSettings = openSettings;
        _refreshNow = refreshNow;
        _quitApp = quitApp;

        _dockController = new TaskbarDockController(this);
        _lastDockedState = _viewModel.FloatingWidgetDockedToTaskbar;
        _lastFloatingLayout = _viewModel.FloatingWidgetLayout;

        var initialRows = CollectActiveRows();
        _lastRowCount = Math.Max(1, initialRows.Count);
        var (defaultFloatW, defaultFloatH) = ComputeDefaultFloatingSize(_lastFloatingLayout, initialRows);
        WindowBoundsPersistence.RestoreFloatingWidgetPosition(
            this,
            _settings,
            _lastFloatingLayout,
            fallbackWidth: defaultFloatW,
            fallbackHeight: defaultFloatH);

        SourceInitialized += OnSourceInitialized;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.TaskbarAutoPositionRequested += OnTaskbarAutoPositionRequested;
        _antigravityViewModel.PropertyChanged += OnAnyProviderPropertyChanged;
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SizeChanged += (_, _) => UpdateVisuals();
        Closed += (_, _) =>
        {
            _dockController.Dispose();
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.TaskbarAutoPositionRequested -= OnTaskbarAutoPositionRequested;
            _antigravityViewModel.PropertyChanged -= OnAnyProviderPropertyChanged;
            SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        };

        UpdateResizeHandlesForMode();
        UpdateVisuals();
        ApplyWindowOpacity(animate: false);
    }

    private bool IsDocked => _viewModel.FloatingWidgetDockedToTaskbar;

    private bool UsesBorderlessBlend => IsDocked
        ? _viewModel.DockedWidgetStyle == DockedWidgetVisualStyle.NativeTaskbarBlend
        : _viewModel.FloatingWidgetStyle == DockedWidgetVisualStyle.NativeTaskbarBlend;

    private bool LocksFullOpacity =>
        IsDocked && _viewModel.DockedWidgetStyle == DockedWidgetVisualStyle.NativeTaskbarBlend;

    private void ScheduleVisualUpdate(bool forceDockLayout = false, bool applyOpacity = false)
    {
        if (forceDockLayout) _pendingForceDockLayout = true;
        if (applyOpacity) _pendingOpacityApply = true;
        if (_visualUpdatePending) return;

        _visualUpdatePending = true;
        Dispatcher.BeginInvoke(() =>
        {
            _visualUpdatePending = false;
            var forceDock = _pendingForceDockLayout;
            var reapplyOpacity = _pendingOpacityApply;
            _pendingForceDockLayout = false;
            _pendingOpacityApply = false;
            if (!IsLoaded) return;

            UpdateVisuals();
            if (reapplyOpacity)
            {
                ApplyWindowOpacity(animate: false);
            }

            if (IsDocked && forceDock)
            {
                _dockController.ReconcileNow(forceLayout: true);
            }
        });
    }

    private void OnAnyProviderPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is
            nameof(AntigravityViewModel.AvailableModels) or
            nameof(AntigravityViewModel.IsLoadingModels) or
            nameof(AntigravityViewModel.ModelsError) or
            nameof(AntigravityViewModel.History) or
            nameof(AntigravityViewModel.LastUpdated) or
            nameof(AntigravityViewModel.RelativeLastUpdated))
        {
            return;
        }

        var layoutChanged = e.PropertyName is
            nameof(AntigravityViewModel.IsEnabled) or
            nameof(AntigravityViewModel.IsActive) or
            nameof(AntigravityViewModel.ResolvedCliPath);
        ScheduleVisualUpdate(forceDockLayout: layoutChanged);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _dockController.Attach();
        SyncDockingMode(forceLayout: true);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BudgetViewModel.FloatingWidgetOpacity))
        {
            Dispatcher.BeginInvoke(() => ApplyWindowOpacity(animate: false));
            return;
        }

        if (e.PropertyName == nameof(BudgetViewModel.FloatingWidgetDockedToTaskbar))
        {
            Dispatcher.BeginInvoke(HandleDockModeTransition);
            return;
        }

        if (e.PropertyName == nameof(BudgetViewModel.FloatingWidgetLayout))
        {
            Dispatcher.BeginInvoke(HandleFloatingLayoutTransition);
            return;
        }

        if (e.PropertyName == nameof(BudgetViewModel.FloatingWidgetTopmost))
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (!IsDocked)
                {
                    Topmost = _viewModel.FloatingWidgetTopmost;
                    _dockController.ApplyTopmostZOrder(_viewModel.FloatingWidgetTopmost);
                }
            });
            return;
        }

        if (e.PropertyName is
            nameof(BudgetViewModel.DailyActivity) or
            nameof(BudgetViewModel.SpendLogs) or
            nameof(BudgetViewModel.DailySpend) or
            nameof(BudgetViewModel.SafeSpendLine) or
            nameof(BudgetViewModel.AvailableModelGroups) or
            nameof(BudgetViewModel.HasDailyActivity) or
            nameof(BudgetViewModel.LastUpdated) or
            nameof(BudgetViewModel.RelativeLastUpdated) or
            nameof(BudgetViewModel.NextRefresh) or
            nameof(BudgetViewModel.NextRefreshMinutes) or
            nameof(BudgetViewModel.CurrentPeriodStart))
        {
            return;
        }

        if (e.PropertyName is
            nameof(BudgetViewModel.TaskbarWidgetLayout) or
            nameof(BudgetViewModel.FloatingWidgetMetrics) or
            nameof(BudgetViewModel.IconStyle) or
            nameof(BudgetViewModel.LiteLLMEnabled) or
            nameof(BudgetViewModel.IsLiteLLMActive) or
            nameof(BudgetViewModel.EndpointUrl))
        {
            ScheduleVisualUpdate(forceDockLayout: true);
            return;
        }

        if (e.PropertyName is
            nameof(BudgetViewModel.DockedWidgetStyle) or
            nameof(BudgetViewModel.FloatingWidgetStyle))
        {
            ScheduleVisualUpdate(applyOpacity: true);
            return;
        }

        ScheduleVisualUpdate();
    }

    private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General)
        {
            Dispatcher.BeginInvoke(UpdateVisuals);
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _dockController.InvalidateUiaCache();
            if (IsDocked)
            {
                _dockController.ReconcileNow(forceLayout: true);
            }
        });
    }

    private void OnTaskbarAutoPositionRequested()
    {
        Dispatcher.BeginInvoke(() =>
        {
            WindowBoundsPersistence.SaveTaskbarOffsetX(null, _settings);
            WindowBoundsPersistence.SaveDockedWidgetWidth(null, _settings);
            _dockController.UpdateCustomPosition(WindowBoundsPersistence.LoadTaskbarMonitor(_settings), null);
            if (IsDocked)
            {
                _dockController.ReconcileNow(forceLayout: true);
            }
        });
    }

    private void HandleDockModeTransition()
    {
        if (_isDraggingFloatingAfterUndock)
        {
            return;
        }

        var nowDocked = IsDocked;
        if (_lastDockedState == nowDocked)
        {
            SyncDockingMode(forceLayout: true);
            return;
        }

        if (!nowDocked && _lastDockedState)
        {
            // Leaving docked mode via Settings/menu -> restore active floating layout dimensions cleanly.
            _dockController.Configure(false, null, null, _ => Width, (_, _, _) => { });
            var activeLayout = _viewModel.FloatingWidgetLayout;
            _lastFloatingLayout = activeLayout;
            var rows = CollectActiveRows();
            _lastRowCount = Math.Max(1, rows.Count);
            var (fallbackW, fallbackH) = ComputeDefaultFloatingSize(activeLayout, rows);
            WindowBoundsPersistence.RestoreFloatingWidgetPosition(
                this,
                _settings,
                activeLayout,
                fallbackWidth: fallbackW,
                fallbackHeight: fallbackH);
            Topmost = _viewModel.FloatingWidgetTopmost;
            _dockController.ApplyTopmostZOrder(_viewModel.FloatingWidgetTopmost);
        }
        else if (nowDocked && !_lastDockedState)
        {
            // Entering docked mode via Settings/menu: save floating bounds only if not currently over a taskbar.
            var source = PresentationSource.FromVisual(this);
            var dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            var dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            var cx = (int)Math.Round((Left + Width / 2.0) * dpiX);
            var cy = (int)Math.Round((Top + Height / 2.0) * dpiY);
            if (TaskbarDockController.FindTaskbarContainingPhysicalPoint(cx, cy) is null)
            {
                WindowBoundsPersistence.SaveFloatingWidgetPosition(this, _settings, _lastFloatingLayout);
            }
        }

        _lastDockedState = nowDocked;
        UpdateResizeHandlesForMode();
        SyncDockingMode(forceLayout: true);
        UpdateVisuals();
        ApplyWindowOpacity(animate: false);
    }

    private void HandleFloatingLayoutTransition()
    {
        var newLayout = _viewModel.FloatingWidgetLayout;
        if (_lastFloatingLayout == newLayout)
        {
            return;
        }

        if (!IsDocked)
        {
            WindowBoundsPersistence.SaveFloatingWidgetSize(Width, Height, _settings, _lastFloatingLayout);
        }

        _lastFloatingLayout = newLayout;
        if (IsDocked)
        {
            return;
        }

        var rows = CollectActiveRows();
        _lastRowCount = Math.Max(1, rows.Count);
        var (targetW, targetH) = ResolveFloatingSizeForLayout(newLayout, rows);
        Width = targetW;
        Height = targetH;
        WindowBoundsPersistence.ClampFloatingWidgetToWorkArea(this);
        WindowBoundsPersistence.SaveFloatingWidgetPosition(this, _settings, newLayout);
        UpdateVisuals();
    }

    private (double Width, double Height) ComputeDefaultFloatingSize(
        FloatingWidgetLayoutMode layout,
        IReadOnlyList<FloatingWidgetRow> rows)
    {
        var rowCount = Math.Max(1, rows.Count);
        if (layout == FloatingWidgetLayoutMode.HorizontalStrip)
        {
            var preferredWidth = Math.Clamp(
                WidgetLayoutFactory.MeasureHorizontalStripWidth(rows, _viewModel.IconStyle),
                WindowBoundsPersistence.MinFloatingWidgetWidth,
                WindowBoundsPersistence.MaxFloatingWidgetWidth);
            return (preferredWidth, WindowBoundsPersistence.DefaultFloatingHorizontalHeight);
        }

        var recommendedHeight = rowCount == 1
            ? WindowBoundsPersistence.DefaultFloatingWidgetHeight
            : Math.Clamp(
                rowCount * 22.0 + 4.0,
                WindowBoundsPersistence.MinFloatingWidgetHeight,
                WindowBoundsPersistence.MaxFloatingWidgetHeight);
        return (WindowBoundsPersistence.DefaultFloatingWidgetWidth, recommendedHeight);
    }

    private (double Width, double Height) ResolveFloatingSizeForLayout(
        FloatingWidgetLayoutMode layout,
        IReadOnlyList<FloatingWidgetRow> rows)
    {
        var (savedW, savedH) = WindowBoundsPersistence.LoadFloatingWidgetSize(_settings, layout);
        var (defaultW, defaultH) = ComputeDefaultFloatingSize(layout, rows);
        return (savedW ?? defaultW, savedH ?? defaultH);
    }

    private void SyncDockingMode(bool forceLayout)
    {
        if (IsDocked)
        {
            Topmost = true;
            _dockController.Configure(
                isDocked: true,
                monitorDeviceName: WindowBoundsPersistence.LoadTaskbarMonitor(_settings),
                customOffsetXDip: WindowBoundsPersistence.LoadTaskbarOffsetX(_settings),
                widthProvider: ResolveDesiredDockedWidth,
                onDockedGeometryChanged: (_, _, _) => Dispatcher.BeginInvoke(UpdateVisuals));

            if (forceLayout)
            {
                _dockController.ReconcileNow(forceLayout: true);
            }
        }
        else
        {
            _dockController.Configure(false, null, null, _ => Width, (_, _, _) => { });
            Topmost = _viewModel.FloatingWidgetTopmost;
            _dockController.ApplyTopmostZOrder(_viewModel.FloatingWidgetTopmost);
        }
    }

    private double ResolveDesiredDockedWidth(double taskbarHeightDip)
    {
        var savedDockedWidth = WindowBoundsPersistence.LoadDockedWidgetWidth(_settings);
        if (savedDockedWidth is double explicitWidth)
        {
            return explicitWidth;
        }

        var rows = CollectActiveRows();
        var renderer = WidgetLayoutFactory.Resolve(isDocked: true, _viewModel.TaskbarWidgetLayout);
        return renderer.MeasurePreferredDockedWidth(rows, taskbarHeightDip, _viewModel.IconStyle);
    }

    private void UpdateResizeHandlesForMode()
    {
        var verticalAndCorner = IsDocked ? Visibility.Collapsed : Visibility.Visible;
        TopResizeThumb.Visibility = verticalAndCorner;
        BottomResizeThumb.Visibility = verticalAndCorner;
        TopLeftResizeThumb.Visibility = verticalAndCorner;
        TopRightResizeThumb.Visibility = verticalAndCorner;
        BottomLeftResizeThumb.Visibility = verticalAndCorner;
        BottomRightResizeThumb.Visibility = verticalAndCorner;

        LeftResizeThumb.Visibility = Visibility.Visible;
        RightResizeThumb.Visibility = Visibility.Visible;
    }

    private void OnRootMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isHovered = true;
        UpdateVisuals();
        ApplyWindowOpacity(animate: true);
    }

    private void OnRootMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isHovered = false;
        UpdateVisuals();
        ApplyWindowOpacity(animate: true);
    }

    private void ApplyWindowOpacity(bool animate)
    {
        // Docked Borderless Blend stays at 100% window opacity so text and bars stay sharp on the taskbar.
        if (LocksFullOpacity)
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = 1.0;
            return;
        }

        var sliderOpacity = Math.Clamp(_viewModel.FloatingWidgetOpacity, 0.0, 1.0);
        var restingOpacity = Math.Max(sliderOpacity, MinHitTestOpacity);
        var targetOpacity = (_isHovered && !_isContextMenuOpen)
            ? Math.Max(sliderOpacity, HoverRevealOpacity)
            : restingOpacity;

        if (!animate)
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = targetOpacity;
            return;
        }

        var anim = new DoubleAnimation
        {
            To = targetOpacity,
            Duration = TimeSpan.FromMilliseconds(140),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        BeginAnimation(OpacityProperty, anim);
    }

    private List<FloatingWidgetRow> CollectActiveRows()
    {
        var rows = new List<FloatingWidgetRow>();
        var liteRow = _viewModel.GetLiteLLMFloatingRow();
        if (liteRow is not null)
        {
            rows.Add(liteRow);
        }

        rows.AddRange(_antigravityViewModel.GetFloatingWidgetRows(
            _viewModel.FloatingWidgetMetrics,
            _viewModel.ShowRemaining));

        if (rows.Count == 0)
        {
            if (_antigravityViewModel.IsActive)
            {
                var bucket = _antigravityViewModel.Snapshot?.MostConstrainedBucket();
                var bucketId = bucket?.Id ?? FloatingMetricKeys.Gemini5h;
                var state = _antigravityViewModel.BuildTrayStateForBucket(bucketId, _viewModel.ShowRemaining);
                var text = bucket is not null
                    ? bucket.FormatPercent(_viewModel.ShowRemaining)
                    : state.CompactText;
                rows.Add(new FloatingWidgetRow(
                    bucketId,
                    FloatingMetricKeys.ShortLabel(bucketId),
                    text,
                    state.Progress,
                    state.PacingStatus,
                    state.IsError,
                    state.HasProgress,
                    ProviderKind.Antigravity));
            }
            else if (_viewModel.IsLiteLLMActive)
            {
                var tray = _viewModel.TrayDisplayState;
                rows.Add(new FloatingWidgetRow(
                    FloatingMetricKeys.LiteLLM,
                    "LLM",
                    _viewModel.MenuBarText,
                    _viewModel.BudgetPercentage,
                    _viewModel.PacingStatus,
                    tray.IsError,
                    tray.HasProgress,
                    ProviderKind.LiteLLM));
            }
            else
            {
                rows.Add(new FloatingWidgetRow(
                    MetricKey: "setup",
                    ShortLabel: "Setup",
                    DisplayText: "Configure",
                    Progress: 0.0,
                    PacingStatus: PacingStatus.Unknown,
                    IsError: false,
                    HasProgress: false,
                    Provider: ProviderKind.LiteLLM));
            }
        }

        return rows;
    }

    private void UpdateVisuals()
    {
        var rows = CollectActiveRows();
        var rowCount = Math.Max(1, rows.Count);
        if (!IsDocked && rowCount != _lastRowCount)
        {
            var activeLayout = _viewModel.FloatingWidgetLayout;
            if (activeLayout == FloatingWidgetLayoutMode.HorizontalStrip)
            {
                var preferredWidth = Math.Clamp(
                    WidgetLayoutFactory.MeasureHorizontalStripWidth(rows, _viewModel.IconStyle),
                    WindowBoundsPersistence.MinFloatingWidgetWidth,
                    WindowBoundsPersistence.MaxFloatingWidgetWidth);
                if ((rowCount > _lastRowCount && Width < preferredWidth - 2.0) || rowCount < _lastRowCount)
                {
                    Width = preferredWidth;
                    WindowBoundsPersistence.ClampFloatingWidgetToWorkArea(this);
                    WindowBoundsPersistence.SaveFloatingWidgetPosition(this, _settings, activeLayout);
                }
            }
            else
            {
                var recommendedHeight = Math.Clamp(
                    rowCount * 22.0 + 4.0,
                    WindowBoundsPersistence.MinFloatingWidgetHeight,
                    WindowBoundsPersistence.MaxFloatingWidgetHeight);
                if ((rowCount > 1 && Height < recommendedHeight - 2.0) || (rowCount == 1 && _lastRowCount > 1))
                {
                    Height = rowCount == 1 ? WindowBoundsPersistence.DefaultFloatingWidgetHeight : recommendedHeight;
                    WindowBoundsPersistence.ClampFloatingWidgetToWorkArea(this);
                    WindowBoundsPersistence.SaveFloatingWidgetPosition(this, _settings, activeLayout);
                }
            }

            _lastRowCount = rowCount;
        }
        else if (IsDocked)
        {
            _lastRowCount = rowCount;
        }

        var isNativeBlend = UsesBorderlessBlend;
        var isDark = IsDocked ? ThemeHelper.IsDarkTaskbarTheme() : ThemeHelper.IsDarkAppTheme(this);
        var worstStatus = rows.Select(r => r.PacingStatus).OrderByDescending(StatusSeverity).FirstOrDefault();
        var primaryRow = rows[0];
        var palette = WidgetMetricCardBuilder.GetPalette(rowCount == 1 ? primaryRow.PacingStatus : worstStatus);

        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : Height;
        var outerRadius = isNativeBlend
            ? 6.0
            : Math.Clamp(Math.Min(height, 32.0) * 0.30, 5.0, 10.0);
        var innerMargin = isNativeBlend ? 3.0 : 2.0;
        LayoutContentHost.Margin = new Thickness(innerMargin);

        var innerWidth = Math.Max(10.0, width - innerMargin * 2.0);
        var innerHeight = Math.Max(10.0, height - innerMargin * 2.0);
        var innerRadius = Math.Clamp(outerRadius - 1.5, 3.0, 8.0);

        // 1. Outer shell: Native Taskbar Blend vs Smoked Glass Pill
        GlassTintLayer.CornerRadius = new CornerRadius(outerRadius);
        if (isNativeBlend)
        {
            GlassTintLayer.Background = _isHovered
                ? new SolidColorBrush(isDark
                    ? MediaColor.FromArgb(26, 255, 255, 255)
                    : MediaColor.FromArgb(18, 15, 23, 42))
                : System.Windows.Media.Brushes.Transparent;
            SpecularRimBorder.Visibility = _isHovered ? Visibility.Visible : Visibility.Collapsed;
            SpecularRimBorder.CornerRadius = new CornerRadius(outerRadius);
            SpecularRimBorder.BorderBrush = new SolidColorBrush(isDark
                ? MediaColor.FromArgb(30, 255, 255, 255)
                : MediaColor.FromArgb(24, 15, 23, 42));
        }
        else
        {
            var glassStart = rowCount > 1
                ? (isDark ? MediaColor.FromRgb(22, 26, 33) : MediaColor.FromRgb(248, 250, 252))
                : (isDark
                    ? WidgetMetricCardBuilder.BlendColor(MediaColor.FromRgb(22, 26, 33), palette.Mid, 0.16)
                    : WidgetMetricCardBuilder.BlendColor(MediaColor.FromRgb(248, 250, 252), palette.Mid, 0.12));
            var glassEnd = isDark
                ? MediaColor.FromRgb(16, 19, 25)
                : MediaColor.FromRgb(236, 241, 248);

            GlassTintLayer.Background = new LinearGradientBrush
            {
                StartPoint = new WpfPoint(0, 0),
                EndPoint = new WpfPoint(1, 1),
                GradientStops =
                [
                    new GradientStop(MediaColor.FromArgb(isDark ? (byte)224 : (byte)238, glassStart.R, glassStart.G, glassStart.B), 0.0),
                    new GradientStop(MediaColor.FromArgb(isDark ? (byte)216 : (byte)232, glassEnd.R, glassEnd.G, glassEnd.B), 1.0)
                ]
            };

            SpecularRimBorder.Visibility = Visibility.Visible;
            SpecularRimBorder.CornerRadius = new CornerRadius(outerRadius);
            var topRimAlpha = (byte)(_isHovered ? (isDark ? 155 : 240) : (isDark ? 95 : 195));
            var midRimAlpha = (byte)(_isHovered ? 135 : 70);
            var bottomRimAlpha = (byte)(_isHovered ? (isDark ? 65 : 72) : (isDark ? 32 : 42));
            SpecularRimBorder.BorderBrush = new LinearGradientBrush
            {
                StartPoint = new WpfPoint(0, 0),
                EndPoint = new WpfPoint(0, 1),
                GradientStops =
                [
                    new GradientStop(MediaColor.FromArgb(topRimAlpha, 255, 255, 255), 0.0),
                    new GradientStop(MediaColor.FromArgb(midRimAlpha, palette.End.R, palette.End.G, palette.End.B), 0.55),
                    new GradientStop(isDark
                        ? MediaColor.FromArgb(bottomRimAlpha, 255, 255, 255)
                        : MediaColor.FromArgb(bottomRimAlpha, 15, 23, 42), 1.0)
                ]
            };
        }

        // 2. Render active layout via lightweight IWidgetLayoutRenderer
        var renderer = WidgetLayoutFactory.Resolve(IsDocked, _viewModel.TaskbarWidgetLayout, _viewModel.FloatingWidgetLayout);
        var renderCtx = new WidgetRenderContext(
            Rows: rows,
            IconStyle: _viewModel.IconStyle,
            LinePosition: _viewModel.LinePosition,
            IsDark: isDark,
            IsNativeTaskbarBlend: isNativeBlend,
            InnerWidth: innerWidth,
            InnerHeight: innerHeight,
            InnerRadius: innerRadius);
        LayoutContentHost.Content = renderer.BuildContent(renderCtx);

        UpdateCombinedTooltip();
    }

    private void UpdateCombinedTooltip()
    {
        var sections = new List<string>();
        if (_viewModel.IsLiteLLMActive)
        {
            sections.Add($"LiteLLM\n{_viewModel.MenuBarTooltipBody}");
        }

        if (_antigravityViewModel.IsActive)
        {
            sections.Add($"Antigravity / Gemini\n{_antigravityViewModel.BuildTooltipBody(null, _viewModel.ShowRemaining)}");
        }

        TooltipTitleText.Text = BudgetViewModel.AppTitle;
        TooltipBodyText.Text = sections.Count > 0
            ? string.Join("\n\n", sections)
            : "No providers configured yet.\nRight-click or open Settings to connect LiteLLM or Antigravity.";
    }

    private Rect GetScreenDipRect() =>
        new(Left, Top, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height);

    // MARK: - Pointer Click, Horizontal Taskbar Slide & Drag-to-Dock / Drag-to-Undock

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsDocked)
        {
            _isPointerDownDocked = true;
            _isDraggingDocked = false;
            _dockDragStartMousePx = Forms.Control.MousePosition;
            _dockDragTaskbar = _dockController.ActiveTaskbar
                ?? TaskbarDockController.FindTaskbarContainingPhysicalPoint(_dockDragStartMousePx.X, _dockDragStartMousePx.Y);
            if (_dockDragTaskbar is not null)
            {
                var phys = _dockController.GetCurrentWindowPhysicalRect();
                _dockDragStartOffsetXDip = phys is LayoutRect r
                    ? (r.Left - _dockDragTaskbar.PhysicalRect.Left) / _dockDragTaskbar.DpiScale
                    : Left - _dockDragTaskbar.DipRect.Left;
                _dockDragCurrentOffsetXDip = _dockDragStartOffsetXDip;
            }

            RootGrid.CaptureMouse();
            e.Handled = true;
            return;
        }

        // Floating mode: double-click opens overview, single-drag moves (and docks if dropped on a taskbar).
        if (e.ClickCount == 2)
        {
            _togglePopover(null, GetScreenDipRect());
            return;
        }

        DragMove();
        TryDockOnDropOrSnapFloating();
    }

    private void OnRootMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_isDraggingFloatingAfterUndock)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                FinishFloatingDragAfterUndock();
                return;
            }

            var pt = Forms.Control.MousePosition;
            _dockController.MoveFloatingCenteredAtPhysicalPoint(pt.X, pt.Y, _undockFloatWidthDip, _undockFloatHeightDip);
            return;
        }

        if (!_isPointerDownDocked || !IsDocked)
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            FinishDockedPointerInteraction(wasClick: !_isDraggingDocked);
            return;
        }

        var cursorPx = Forms.Control.MousePosition;
        var dxPx = cursorPx.X - _dockDragStartMousePx.X;
        var dyPx = cursorPx.Y - _dockDragStartMousePx.Y;

        if (!_isDraggingDocked)
        {
            if (Math.Abs(dxPx) < DockDragThresholdPx && Math.Abs(dyPx) < DockDragThresholdPx)
            {
                return;
            }

            if (_viewModel.FloatingWidgetTaskbarLocked)
            {
                return;
            }

            _isDraggingDocked = true;
            _dockController.SuspendSync();
        }

        if (_dockDragTaskbar is null)
        {
            return;
        }

        var scale = _dockDragTaskbar.DpiScale;
        var physTb = _dockDragTaskbar.PhysicalRect;
        var verticalDistanceDip = (cursorPx.Y < physTb.Top
            ? physTb.Top - cursorPx.Y
            : cursorPx.Y > physTb.Bottom
                ? cursorPx.Y - physTb.Bottom
                : 0.0) / scale;
        if (verticalDistanceDip >= TaskbarPlacementPolicy.UndockVerticalThreshold)
        {
            TransitionDockedDragToFloatingDrag(cursorPx);
            return;
        }

        // Check if dragging horizontally onto another monitor's taskbar.
        var hoveredTaskbar = TaskbarDockController.FindTaskbarContainingPhysicalPoint(cursorPx.X, cursorPx.Y);
        if (hoveredTaskbar is not null && hoveredTaskbar.Handle != _dockDragTaskbar.Handle)
        {
            _dockDragTaskbar = hoveredTaskbar;
            _dockDragStartMousePx = cursorPx;
            var newScale = hoveredTaskbar.DpiScale;
            var currentW = ActualWidth > 0 ? ActualWidth : Width;
            _dockDragStartOffsetXDip = (cursorPx.X / newScale) - hoveredTaskbar.DipRect.Left - currentW / 2.0;
            dxPx = 0;
        }

        var widthDip = ActualWidth > 0 ? ActualWidth : Width;
        var heightDip = ActualHeight > 0 ? ActualHeight : Height;
        var deltaDipX = dxPx / _dockDragTaskbar.DpiScale;
        _dockDragCurrentOffsetXDip = TaskbarPlacementPolicy.ClampHorizontalOffset(
            _dockDragTaskbar.DipRect,
            _dockDragStartOffsetXDip + deltaDipX,
            widthDip);

        _dockController.MoveDockedHorizontally(_dockDragTaskbar, _dockDragCurrentOffsetXDip, widthDip, heightDip);
    }

    private void TransitionDockedDragToFloatingDrag(System.Drawing.Point cursorPx)
    {
        var activeLayout = _viewModel.FloatingWidgetLayout;
        _lastFloatingLayout = activeLayout;
        var rows = CollectActiveRows();
        _lastRowCount = Math.Max(1, rows.Count);
        (_undockFloatWidthDip, _undockFloatHeightDip) = ResolveFloatingSizeForLayout(activeLayout, rows);

        _isPointerDownDocked = false;
        _isDraggingDocked = false;
        _isDraggingFloatingAfterUndock = true;
        _lastDockedState = false;

        // Immediately detach taskbar ownership and WS_EX_NOACTIVATE while keeping mouse capture
        // and keeping the widget visible above windows until the user releases the mouse button.
        _dockController.DetachForUndock(floatingTopmost: true);
        _viewModel.FloatingWidgetDockedToTaskbar = false;

        Topmost = true;
        Width = _undockFloatWidthDip;
        Height = _undockFloatHeightDip;
        UpdateResizeHandlesForMode();
        UpdateVisuals();
        ApplyWindowOpacity(animate: false);

        _dockController.MoveFloatingCenteredAtPhysicalPoint(
            cursorPx.X,
            cursorPx.Y,
            _undockFloatWidthDip,
            _undockFloatHeightDip);
    }

    private void FinishFloatingDragAfterUndock()
    {
        _isDraggingFloatingAfterUndock = false;
        if (RootGrid.IsMouseCaptured)
        {
            RootGrid.ReleaseMouseCapture();
        }

        TryDockOnDropOrSnapFloating();
        if (!IsDocked)
        {
            Topmost = _viewModel.FloatingWidgetTopmost;
            _dockController.ApplyTopmostZOrder(_viewModel.FloatingWidgetTopmost);
        }
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDraggingFloatingAfterUndock)
        {
            FinishFloatingDragAfterUndock();
            e.Handled = true;
            return;
        }

        if (!_isPointerDownDocked)
        {
            return;
        }

        FinishDockedPointerInteraction(wasClick: !_isDraggingDocked);
        e.Handled = true;
    }

    private void OnRootLostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_isDraggingFloatingAfterUndock)
        {
            FinishFloatingDragAfterUndock();
            return;
        }

        if (_isPointerDownDocked)
        {
            FinishDockedPointerInteraction(wasClick: false);
        }
    }

    private void FinishDockedPointerInteraction(bool wasClick)
    {
        var dragged = _isDraggingDocked;
        var taskbar = _dockDragTaskbar;

        _isPointerDownDocked = false;
        _isDraggingDocked = false;
        if (RootGrid.IsMouseCaptured)
        {
            RootGrid.ReleaseMouseCapture();
        }

        if (wasClick)
        {
            _togglePopover(null, GetScreenDipRect());
            return;
        }

        if (dragged && taskbar is not null)
        {
            WindowBoundsPersistence.SaveTaskbarMonitor(taskbar.MonitorDeviceName, _settings);
            WindowBoundsPersistence.SaveTaskbarOffsetX(_dockDragCurrentOffsetXDip, _settings);
            _dockController.UpdateCustomPosition(taskbar.MonitorDeviceName, _dockDragCurrentOffsetXDip);
            _dockController.ResumeSync(forceLayout: true);
        }
        else
        {
            _dockController.ResumeSync(forceLayout: false);
        }
    }

    private void TryDockOnDropOrSnapFloating()
    {
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : Height;

        int centerPxX;
        int centerPxY;
        if (_dockController.GetCurrentWindowPhysicalRect() is LayoutRect phys)
        {
            centerPxX = (int)Math.Round(phys.CenterX);
            centerPxY = (int)Math.Round(phys.CenterY);
        }
        else
        {
            var source = PresentationSource.FromVisual(this);
            var dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            var dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            centerPxX = (int)Math.Round((Left + width / 2.0) * dpiX);
            centerPxY = (int)Math.Round((Top + height / 2.0) * dpiY);
        }

        var targetTaskbar = TaskbarDockController.FindTaskbarContainingPhysicalPoint(centerPxX, centerPxY);
        if (targetTaskbar is not null)
        {
            var widgetOnTargetDip = new LayoutRect(
                (centerPxX / targetTaskbar.DpiScale) - width / 2.0,
                (centerPxY / targetTaskbar.DpiScale) - height / 2.0,
                width,
                height);
            if (TaskbarPlacementPolicy.ShouldDockOnRelease(widgetOnTargetDip, targetTaskbar.DipRect))
            {
                var dropOffset = TaskbarPlacementPolicy.ClampHorizontalOffset(
                    targetTaskbar.DipRect,
                    widgetOnTargetDip.Left - targetTaskbar.DipRect.Left,
                    width);
                WindowBoundsPersistence.SaveTaskbarMonitor(targetTaskbar.MonitorDeviceName, _settings);
                WindowBoundsPersistence.SaveTaskbarOffsetX(dropOffset, _settings);
                _viewModel.FloatingWidgetDockedToTaskbar = true;
                return;
            }
        }

        WindowBoundsPersistence.SnapFloatingWidgetToScreenEdges(this);
        WindowBoundsPersistence.SaveFloatingWidgetPosition(this, _settings, _viewModel.FloatingWidgetLayout);
    }

    // MARK: - Resize Handlers

    private void OnResizeDragStarted(object sender, DragStartedEventArgs e)
    {
        if (IsDocked)
        {
            _dockController.SuspendSync();
        }
    }

    private void ResizeFromLeft(double deltaX)
    {
        var minW = IsDocked ? WindowBoundsPersistence.MinDockedWidgetWidth : WindowBoundsPersistence.MinFloatingWidgetWidth;
        var maxW = IsDocked ? WindowBoundsPersistence.MaxDockedWidgetWidth : WindowBoundsPersistence.MaxFloatingWidgetWidth;
        var rightEdge = Left + Width;
        var newWidth = Math.Clamp(Width - deltaX, minW, maxW);
        Width = newWidth;
        Left = rightEdge - newWidth;
    }

    private void ResizeFromRight(double deltaX)
    {
        var minW = IsDocked ? WindowBoundsPersistence.MinDockedWidgetWidth : WindowBoundsPersistence.MinFloatingWidgetWidth;
        var maxW = IsDocked ? WindowBoundsPersistence.MaxDockedWidgetWidth : WindowBoundsPersistence.MaxFloatingWidgetWidth;
        Width = Math.Clamp(Width + deltaX, minW, maxW);
    }

    private void ResizeFromTop(double deltaY)
    {
        var bottomEdge = Top + Height;
        var newHeight = Math.Clamp(
            Height - deltaY,
            WindowBoundsPersistence.MinFloatingWidgetHeight,
            WindowBoundsPersistence.MaxFloatingWidgetHeight);
        Height = newHeight;
        Top = bottomEdge - newHeight;
    }

    private void ResizeFromBottom(double deltaY)
    {
        Height = Math.Clamp(
            Height + deltaY,
            WindowBoundsPersistence.MinFloatingWidgetHeight,
            WindowBoundsPersistence.MaxFloatingWidgetHeight);
    }

    private void OnLeftResizeDragDelta(object sender, DragDeltaEventArgs e) { ResizeFromLeft(e.HorizontalChange); UpdateVisuals(); }
    private void OnRightResizeDragDelta(object sender, DragDeltaEventArgs e) { ResizeFromRight(e.HorizontalChange); UpdateVisuals(); }
    private void OnTopResizeDragDelta(object sender, DragDeltaEventArgs e) { ResizeFromTop(e.VerticalChange); UpdateVisuals(); }
    private void OnBottomResizeDragDelta(object sender, DragDeltaEventArgs e) { ResizeFromBottom(e.VerticalChange); UpdateVisuals(); }
    private void OnTopLeftResizeDragDelta(object sender, DragDeltaEventArgs e) { ResizeFromLeft(e.HorizontalChange); ResizeFromTop(e.VerticalChange); UpdateVisuals(); }
    private void OnTopRightResizeDragDelta(object sender, DragDeltaEventArgs e) { ResizeFromRight(e.HorizontalChange); ResizeFromTop(e.VerticalChange); UpdateVisuals(); }
    private void OnBottomLeftResizeDragDelta(object sender, DragDeltaEventArgs e) { ResizeFromLeft(e.HorizontalChange); ResizeFromBottom(e.VerticalChange); UpdateVisuals(); }
    private void OnBottomRightResizeDragDelta(object sender, DragDeltaEventArgs e) { ResizeFromRight(e.HorizontalChange); ResizeFromBottom(e.VerticalChange); UpdateVisuals(); }

    private void OnResizeDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (IsDocked)
        {
            WindowBoundsPersistence.SaveDockedWidgetWidth(Width, _settings);
            if (_dockController.ActiveTaskbar is { } tb && WindowBoundsPersistence.LoadTaskbarOffsetX(_settings) is not null)
            {
                var updatedOffset = TaskbarPlacementPolicy.ClampHorizontalOffset(tb.DipRect, Left - tb.DipRect.Left, Width);
                WindowBoundsPersistence.SaveTaskbarOffsetX(updatedOffset, _settings);
                _dockController.UpdateCustomPosition(tb.MonitorDeviceName, updatedOffset);
            }

            _dockController.ResumeSync(forceLayout: true);
            return;
        }

        WindowBoundsPersistence.SaveFloatingWidgetPosition(this, _settings, _viewModel.FloatingWidgetLayout);
    }

    // MARK: - Context Menu

    private void OnMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var menu = AppContextMenuFactory.Create(
            _viewModel,
            openOverview: () => _togglePopover(null, GetScreenDipRect()),
            openDashboard: _openDashboard,
            refreshNow: _refreshNow,
            openSettings: _openSettings,
            quitApp: _quitApp);

        menu.Opened += (_, _) =>
        {
            _isContextMenuOpen = true;
            ApplyWindowOpacity(animate: false);
        };
        menu.Closed += (_, _) =>
        {
            _isContextMenuOpen = false;
            ApplyWindowOpacity(animate: true);
        };

        if (IsDocked)
        {
            // Required with WS_EX_NOACTIVATE so clicking outside dismisses the context menu cleanly.
            _dockController.BringWindowToForegroundForMenu();
        }

        menu.IsOpen = true;
    }

    private static int StatusSeverity(PacingStatus status) => status switch
    {
        PacingStatus.OverPace => 4,
        PacingStatus.NearLimit => 3,
        PacingStatus.OnTrack => 2,
        PacingStatus.UnderPace => 1,
        _ => 0
    };
}
