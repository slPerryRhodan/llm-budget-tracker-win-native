using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using LLMBudgetTracker.App.Services;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;
using LLMBudgetTracker.Core.ViewModels;
using Microsoft.Win32;
using MediaColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;
using WpfSize = System.Windows.Size;

namespace LLMBudgetTracker.App.Views;

/// <summary>
/// Slim, luminous, per-pixel transparent floating progress bar widget supporting
/// true 0%-100% opacity (including content) with smooth hover reveal, 4-edge/4-corner
/// resizing, proportional content scaling, 4-color pacing gradients, screen-edge snapping,
/// and on-demand Always on Top pinning.
/// </summary>
public partial class FloatingWidgetWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;

    // Keeps hit-testing alive at 0% slider opacity (alpha >= 2/255, visually invisible)
    // so Hover Reveal still works reliably even when set to 0%.
    private const double MinHitTestOpacity = 0.008;
    private const double HoverRevealOpacity = 0.90;

    private readonly BudgetViewModel _viewModel;
    private readonly AntigravityViewModel _antigravityViewModel;
    private readonly ISettingsStore _settings;
    private readonly Action<ProviderKind?> _openPopover;

    private bool _isHovered;
    private bool _isContextMenuOpen;
    private int _lastRowCount = 1;

    public FloatingWidgetWindow(
        BudgetViewModel viewModel,
        AntigravityViewModel antigravityViewModel,
        ISettingsStore settings,
        Action<ProviderKind?> openPopover)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _antigravityViewModel = antigravityViewModel;
        _settings = settings;
        _openPopover = openPopover;

        WindowBoundsPersistence.RestoreFloatingWidgetPosition(this, _settings);

        SourceInitialized += OnSourceInitialized;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _antigravityViewModel.PropertyChanged += OnAnyProviderPropertyChanged;
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
        SizeChanged += (_, _) => UpdateVisuals();
        Closed += (_, _) =>
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _antigravityViewModel.PropertyChanged -= OnAnyProviderPropertyChanged;
            SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
        };

        UpdateVisuals();
        ApplyWindowOpacity(animate: false);
    }

    private void OnAnyProviderPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        Dispatcher.BeginInvoke(UpdateVisuals);

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            var exStyle = GetWindowLong(hwnd, GwlExStyle);
            _ = SetWindowLong(hwnd, GwlExStyle, exStyle | WsExToolWindow);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (e.PropertyName == nameof(BudgetViewModel.FloatingWidgetOpacity))
            {
                ApplyWindowOpacity(animate: false);
                return;
            }

            UpdateVisuals();
        });
    }

    private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General)
        {
            Dispatcher.BeginInvoke(UpdateVisuals);
        }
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

        // Fallback if user unchecked everything: show whichever provider is active.
        if (rows.Count == 0)
        {
            if (_antigravityViewModel.IsEnabled)
            {
                var agSlot = _antigravityViewModel.GetTraySlots(_viewModel.ShowRemaining, includeBadge: false).FirstOrDefault();
                if (agSlot is not null)
                {
                    rows.Add(new FloatingWidgetRow(
                        agSlot.BucketId,
                        FloatingMetricKeys.ShortLabel(agSlot.BucketId),
                        agSlot.DisplayState.CompactText,
                        agSlot.DisplayState.Progress,
                        agSlot.DisplayState.PacingStatus,
                        agSlot.DisplayState.IsError,
                        agSlot.DisplayState.HasProgress,
                        ProviderKind.Antigravity));
                }
            }
            else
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
        }

        return rows;
    }

    private void UpdateVisuals()
    {
        Topmost = _viewModel.FloatingWidgetTopmost;

        var rows = CollectActiveRows();
        var rowCount = Math.Max(1, rows.Count);
        if (rowCount != _lastRowCount)
        {
            var recommendedHeight = Math.Clamp(rowCount * 22.0 + 4.0, WindowBoundsPersistence.MinFloatingWidgetHeight, WindowBoundsPersistence.MaxFloatingWidgetHeight);
            if ((rowCount > 1 && Height < recommendedHeight - 2.0) || (rowCount == 1 && _lastRowCount > 1))
            {
                Height = rowCount == 1 ? WindowBoundsPersistence.DefaultFloatingWidgetHeight : recommendedHeight;
            }
            _lastRowCount = rowCount;
        }

        var isDark = ThemeHelper.IsDarkAppTheme(this);
        var worstStatus = rows.Select(r => r.PacingStatus).OrderByDescending(StatusSeverity).FirstOrDefault();
        var primaryRow = rows[0];
        var palette = GetPalette(rowCount == 1 ? primaryRow.PacingStatus : worstStatus);
        var progress = Math.Clamp(primaryRow.Progress, 0.0, 1.0);

        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : Height;
        var outerRadius = Math.Clamp(Math.Min(height, 32.0) * 0.30, 5.0, 10.0);
        var innerWidth = Math.Max(10.0, width - 4.0);
        var innerHeight = Math.Max(10.0, height - 4.0);
        var innerRadius = Math.Clamp(outerRadius - 2.0, 3.0, 8.0);

        // 1. Sleek status-tinted smoked/frosted glass surface
        // In multi-row mode keep the outer shell neutral smoked glass so each row carries
        // its own independent status tint without one red/orange row bleeding into green rows.
        GlassTintLayer.CornerRadius = new CornerRadius(outerRadius);
        var glassStart = rowCount > 1
            ? (isDark ? MediaColor.FromRgb(22, 26, 33) : MediaColor.FromRgb(248, 250, 252))
            : (isDark
                ? BlendColor(MediaColor.FromRgb(22, 26, 33), palette.Mid, 0.16)
                : BlendColor(MediaColor.FromRgb(248, 250, 252), palette.Mid, 0.12));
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

        // 2. Specular glass rim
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

        // Tooltip combines enabled providers
        UpdateCombinedTooltip();

        var trackBrush = new SolidColorBrush(isDark
            ? MediaColor.FromArgb(34, 255, 255, 255)
            : MediaColor.FromArgb(24, 15, 23, 42));

        if (rows.Count > 1)
        {
            SingleRowContainer.Visibility = Visibility.Collapsed;
            MultiRowGrid.Visibility = Visibility.Visible;
            RenderMultiRows(rows, isDark, innerWidth, innerHeight, innerRadius, trackBrush);
            return;
        }

        SingleRowContainer.Visibility = Visibility.Visible;
        MultiRowGrid.Visibility = Visibility.Collapsed;

        // 3. Single-row typography & icon sizing
        BudgetLabel.FontSize = Math.Clamp(height * 0.48, 9.5, 28.0);
        BudgetLabel.Text = primaryRow.Provider == ProviderKind.Antigravity
            ? $"{primaryRow.ShortLabel} {primaryRow.DisplayText}"
            : primaryRow.DisplayText;

        var defaultForeground = new SolidColorBrush(isDark
            ? MediaColor.FromRgb(250, 252, 255)
            : MediaColor.FromRgb(18, 22, 28));
        BudgetLabel.Foreground = defaultForeground;
        LabelShadowEffect.Opacity = isDark ? 0.68 : 0.0;

        var fillGradient = new LinearGradientBrush
        {
            StartPoint = new WpfPoint(0, 0.5),
            EndPoint = new WpfPoint(1, 0.5),
            GradientStops =
            [
                new GradientStop(palette.Start, 0.0),
                new GradientStop(palette.Mid, 0.55),
                new GradientStop(palette.End, 1.0)
            ]
        };

        ProgressTrack.Visibility = Visibility.Collapsed;
        ProgressLeadingGlow.Visibility = Visibility.Collapsed;
        RingContainer.Visibility = Visibility.Collapsed;
        StatusDot.Visibility = Visibility.Collapsed;

        switch (_viewModel.IconStyle)
        {
            case MenuBarIconStyle.Bar:
            {
                ProgressTrack.Visibility = Visibility.Visible;
                ProgressTrack.Background = trackBrush;
                ProgressTrack.CornerRadius = new CornerRadius(innerRadius);
                ProgressTrack.VerticalAlignment = VerticalAlignment.Stretch;
                ProgressTrack.Height = double.NaN;

                var fillWidth = innerWidth * progress;
                ProgressFill.CornerRadius = new CornerRadius(Math.Max(2.0, innerRadius - 0.5));
                ProgressFill.Background = fillGradient;
                ProgressFill.Opacity = isDark ? 0.88 : 0.50;
                ProgressFill.Width = fillWidth;
                ProgressSheen.Height = Math.Max(4.0, innerHeight * 0.46);
                ProgressSheen.Visibility = Visibility.Visible;

                if (fillWidth >= 6.0 && progress < 0.995)
                {
                    ProgressLeadingGlow.Visibility = Visibility.Visible;
                    ProgressLeadingGlow.Background = new SolidColorBrush(MediaColor.FromArgb(
                        isDark ? (byte)175 : (byte)125,
                        palette.Glow.R,
                        palette.Glow.G,
                        palette.Glow.B));
                    ProgressLeadingGlow.Margin = new Thickness(Math.Max(0, fillWidth - 5.0), 0, 0, 0);
                }

                break;
            }

            case MenuBarIconStyle.Line:
            {
                var lineHeight = Math.Clamp(height * 0.14, 2.5, 5.5);
                var lineRadius = lineHeight / 2.0;
                var align = _viewModel.LinePosition == MenuBarLinePosition.Above
                    ? VerticalAlignment.Top
                    : VerticalAlignment.Bottom;

                ProgressTrack.Visibility = Visibility.Visible;
                ProgressTrack.Background = trackBrush;
                ProgressTrack.CornerRadius = new CornerRadius(lineRadius);
                ProgressTrack.VerticalAlignment = align;
                ProgressTrack.Height = lineHeight;

                var fillWidth = innerWidth * progress;
                ProgressFill.CornerRadius = new CornerRadius(lineRadius);
                ProgressFill.Background = fillGradient;
                ProgressFill.Opacity = 0.95;
                ProgressFill.Width = fillWidth;
                ProgressSheen.Visibility = Visibility.Collapsed;

                if (fillWidth >= 6.0 && progress < 0.995)
                {
                    ProgressLeadingGlow.Visibility = Visibility.Visible;
                    ProgressLeadingGlow.Background = new SolidColorBrush(MediaColor.FromArgb(190, palette.Glow.R, palette.Glow.G, palette.Glow.B));
                    ProgressLeadingGlow.Margin = new Thickness(Math.Max(0, fillWidth - 5.0), 0, 0, 0);
                }

                break;
            }

            case MenuBarIconStyle.Ring:
            {
                var ringSize = Math.Clamp(height * 0.58, 10.0, 34.0);
                var stroke = Math.Clamp(ringSize * 0.17, 1.7, 4.0);
                var diameter = Math.Max(6.0, ringSize - stroke);

                RingContainer.Visibility = Visibility.Visible;
                RingContainer.Width = ringSize;
                RingContainer.Height = ringSize;
                RingContainer.Margin = new Thickness(0, 0, Math.Clamp(height * 0.20, 4.0, 8.0), 0);

                RingTrack.Width = diameter;
                RingTrack.Height = diameter;
                Canvas.SetLeft(RingTrack, stroke / 2.0);
                Canvas.SetTop(RingTrack, stroke / 2.0);
                RingTrack.Stroke = trackBrush;
                RingTrack.StrokeThickness = stroke;

                RingArc.Stroke = fillGradient;
                RingArc.StrokeThickness = stroke;
                RingArc.Data = CreateRingArcGeometry(ringSize / 2.0, diameter / 2.0, progress);
                break;
            }

            case MenuBarIconStyle.Dot:
            {
                var dotSize = Math.Clamp(height * 0.32, 6.0, 16.0);
                StatusDot.Visibility = Visibility.Visible;
                StatusDot.Width = dotSize;
                StatusDot.Height = dotSize;
                StatusDot.Margin = new Thickness(0, 0, Math.Clamp(height * 0.20, 4.0, 8.0), 0);
                StatusDot.Fill = fillGradient;
                DotGlowEffect.Color = palette.Glow;
                DotGlowEffect.Opacity = isDark ? 0.85 : 0.45;
                break;
            }

            case MenuBarIconStyle.ColoredText:
                BudgetLabel.Foreground = new SolidColorBrush(isDark ? palette.End : palette.Start);
                break;

            case MenuBarIconStyle.TextOnly:
            default:
                break;
        }
    }

    private static Geometry? CreateRingArcGeometry(double center, double radius, double progress)
    {
        if (progress <= 0.001) return null;

        if (progress >= 0.999)
        {
            return new EllipseGeometry(new WpfPoint(center, center), radius, radius);
        }

        var angleDeg = progress * 360.0;
        var angleRad = (angleDeg - 90.0) * Math.PI / 180.0;
        var startPt = new WpfPoint(center, center - radius);
        var endPt = new WpfPoint(center + radius * Math.Cos(angleRad), center + radius * Math.Sin(angleRad));

        var figure = new PathFigure { StartPoint = startPt, IsClosed = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = endPt,
            Size = new WpfSize(radius, radius),
            IsLargeArc = angleDeg > 180.0,
            SweepDirection = SweepDirection.Clockwise
        });

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }

    // MARK: - 4-Edge & 4-Corner Resize Handlers

    private void ResizeFromLeft(double deltaX)
    {
        var rightEdge = Left + Width;
        var newWidth = Math.Clamp(
            Width - deltaX,
            WindowBoundsPersistence.MinFloatingWidgetWidth,
            WindowBoundsPersistence.MaxFloatingWidgetWidth);
        Width = newWidth;
        Left = rightEdge - newWidth;
    }

    private void ResizeFromRight(double deltaX)
    {
        Width = Math.Clamp(
            Width + deltaX,
            WindowBoundsPersistence.MinFloatingWidgetWidth,
            WindowBoundsPersistence.MaxFloatingWidgetWidth);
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
        WindowBoundsPersistence.SaveFloatingWidgetPosition(this, _settings);
    }

    private void UpdateCombinedTooltip()
    {
        var sections = new List<string>();
        if (_viewModel.LiteLLMEnabled)
        {
            sections.Add($"LiteLLM\n{_viewModel.MenuBarTooltipBody}");
        }

        if (_antigravityViewModel.IsEnabled)
        {
            sections.Add($"Antigravity / Gemini\n{_antigravityViewModel.BuildTooltipBody(null, _viewModel.ShowRemaining)}");
        }

        TooltipTitleText.Text = BudgetViewModel.AppTitle;
        TooltipBodyText.Text = sections.Count > 0 ? string.Join("\n\n", sections) : _viewModel.MenuBarTooltipBody;
    }

    private void RenderMultiRows(
        IReadOnlyList<FloatingWidgetRow> rows,
        bool isDark,
        double innerWidth,
        double innerHeight,
        double innerRadius,
        SolidColorBrush trackBrush)
    {
        MultiRowGrid.Children.Clear();
        var rowHeight = Math.Max(14.0, (innerHeight - Math.Max(0, rows.Count - 1) * 2.0) / rows.Count);
        var fontSize = Math.Clamp(rowHeight * 0.56, 9.0, 18.0);
        var fg = new SolidColorBrush(isDark ? MediaColor.FromRgb(250, 252, 255) : MediaColor.FromRgb(18, 22, 28));
        var labelFg = new SolidColorBrush(isDark ? MediaColor.FromArgb(225, 255, 255, 255) : MediaColor.FromArgb(195, 15, 23, 42));
        var rowRadius = Math.Clamp(innerRadius * 0.78, 3.0, 6.0);
        var fillRadius = Math.Max(2.0, rowRadius - 0.5);

        var sheenBrush = new LinearGradientBrush
        {
            StartPoint = new WpfPoint(0, 0),
            EndPoint = new WpfPoint(0, 1),
            GradientStops =
            [
                new GradientStop(MediaColor.FromArgb(0x48, 255, 255, 255), 0.0),
                new GradientStop(MediaColor.FromArgb(0x12, 255, 255, 255), 0.65),
                new GradientStop(MediaColor.FromArgb(0x00, 255, 255, 255), 1.0)
            ]
        };

        DropShadowEffect? CreateTextShadow() => isDark
            ? new DropShadowEffect
            {
                BlurRadius = 4,
                ShadowDepth = 1,
                Direction = 270,
                Opacity = 0.68,
                Color = MediaColor.FromRgb(0, 0, 0)
            }
            : null;

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var pal = GetPalette(row.PacingStatus);
            var rowProgress = Math.Clamp(row.Progress, 0.0, 1.0);
            var fillGrad = new LinearGradientBrush
            {
                StartPoint = new WpfPoint(0, 0.5),
                EndPoint = new WpfPoint(1, 0.5),
                GradientStops =
                [
                    new GradientStop(pal.Start, 0.0),
                    new GradientStop(pal.Mid, 0.55),
                    new GradientStop(pal.End, 1.0)
                ]
            };

            // Per-row subtle tinted smoked track so every row matches single-bar color harmony
            var rowTintStart = isDark
                ? BlendColor(MediaColor.FromRgb(30, 35, 43), pal.Mid, 0.18)
                : BlendColor(MediaColor.FromRgb(235, 240, 247), pal.Mid, 0.14);
            var rowTintEnd = isDark
                ? MediaColor.FromRgb(26, 30, 38)
                : MediaColor.FromRgb(226, 232, 240);
            var rowTrackBg = new LinearGradientBrush
            {
                StartPoint = new WpfPoint(0, 0.5),
                EndPoint = new WpfPoint(1, 0.5),
                GradientStops =
                [
                    new GradientStop(MediaColor.FromArgb(isDark ? (byte)215 : (byte)195, rowTintStart.R, rowTintStart.G, rowTintStart.B), 0.0),
                    new GradientStop(MediaColor.FromArgb(isDark ? (byte)175 : (byte)160, rowTintEnd.R, rowTintEnd.G, rowTintEnd.B), 1.0)
                ]
            };

            var rowBorder = new Border
            {
                Background = _viewModel.IconStyle is MenuBarIconStyle.Bar or MenuBarIconStyle.Line
                    ? rowTrackBg
                    : trackBrush,
                CornerRadius = new CornerRadius(rowRadius),
                ClipToBounds = true,
                Margin = new Thickness(0, i == 0 ? 0 : 1, 0, i == rows.Count - 1 ? 0 : 1)
            };

            var rowGrid = new Grid();
            var fillWidth = Math.Max(0.0, innerWidth * rowProgress);

            switch (_viewModel.IconStyle)
            {
                case MenuBarIconStyle.Line:
                {
                    var lineHeight = Math.Clamp(rowHeight * 0.16, 2.0, 4.5);
                    var lineRadius = lineHeight / 2.0;
                    var align = _viewModel.LinePosition == MenuBarLinePosition.Above
                        ? VerticalAlignment.Top
                        : VerticalAlignment.Bottom;

                    if (row.HasProgress && fillWidth > 0.5)
                    {
                        var lineTrack = new Border
                        {
                            Background = trackBrush,
                            CornerRadius = new CornerRadius(lineRadius),
                            VerticalAlignment = align,
                            Height = lineHeight,
                            ClipToBounds = true
                        };
                        var lineGrid = new Grid();
                        lineGrid.Children.Add(new Border
                        {
                            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                            Width = fillWidth,
                            CornerRadius = new CornerRadius(lineRadius),
                            Background = fillGrad,
                            Opacity = 0.95
                        });
                        if (fillWidth >= 6.0 && rowProgress < 0.995)
                        {
                            lineGrid.Children.Add(new Border
                            {
                                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                                Width = 10,
                                IsHitTestVisible = false,
                                Background = new SolidColorBrush(MediaColor.FromArgb(190, pal.Glow.R, pal.Glow.G, pal.Glow.B)),
                                Margin = new Thickness(Math.Max(0, fillWidth - 5.0), 0, 0, 0),
                                Effect = new BlurEffect { Radius = 7 }
                            });
                        }

                        lineTrack.Child = lineGrid;
                        rowGrid.Children.Add(lineTrack);
                    }

                    break;
                }

                case MenuBarIconStyle.Bar:
                default:
                {
                    if (row.HasProgress && fillWidth > 0.5)
                    {
                        var sheen = new Border
                        {
                            VerticalAlignment = VerticalAlignment.Top,
                            Height = Math.Max(4.0, rowHeight * 0.46),
                            Background = sheenBrush
                        };

                        var fillBorder = new Border
                        {
                            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                            Width = fillWidth,
                            CornerRadius = new CornerRadius(fillRadius),
                            ClipToBounds = true,
                            Background = fillGrad,
                            Opacity = isDark ? 0.88 : 0.50,
                            Child = sheen
                        };
                        rowGrid.Children.Add(fillBorder);

                        // Soft luminous glow at the leading edge of the fill (identical to single-bar mode)
                        if (fillWidth >= 6.0 && rowProgress < 0.995)
                        {
                            rowGrid.Children.Add(new Border
                            {
                                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                                Width = 10,
                                IsHitTestVisible = false,
                                Background = new SolidColorBrush(MediaColor.FromArgb(
                                    isDark ? (byte)175 : (byte)125,
                                    pal.Glow.R,
                                    pal.Glow.G,
                                    pal.Glow.B)),
                                Margin = new Thickness(Math.Max(0, fillWidth - 5.0), 0, 0, 0),
                                Effect = new BlurEffect { Radius = 7 }
                            });
                        }
                    }

                    break;
                }

                case MenuBarIconStyle.ColoredText:
                case MenuBarIconStyle.TextOnly:
                case MenuBarIconStyle.Dot:
                case MenuBarIconStyle.Ring:
                    break;
            }

            var content = new DockPanel
            {
                Margin = new Thickness(6, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };

            var leftStack = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            if (_viewModel.IconStyle == MenuBarIconStyle.Dot)
            {
                var dotSize = Math.Clamp(rowHeight * 0.34, 5.0, 11.0);
                leftStack.Children.Add(new System.Windows.Shapes.Ellipse
                {
                    Width = dotSize,
                    Height = dotSize,
                    Margin = new Thickness(0, 0, 5, 0),
                    Fill = fillGrad,
                    Effect = new DropShadowEffect
                    {
                        BlurRadius = 6,
                        ShadowDepth = 0,
                        Color = pal.Glow,
                        Opacity = isDark ? 0.85 : 0.45
                    }
                });
            }

            var tag = new TextBlock
            {
                Text = row.ShortLabel,
                FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas, Segoe UI"),
                FontWeight = FontWeights.Bold,
                FontSize = Math.Max(8.5, fontSize * 0.88),
                Foreground = labelFg,
                VerticalAlignment = VerticalAlignment.Center,
                Effect = CreateTextShadow()
            };
            leftStack.Children.Add(tag);
            DockPanel.SetDock(leftStack, Dock.Left);
            content.Children.Add(leftStack);

            var valueBrush = _viewModel.IconStyle == MenuBarIconStyle.ColoredText
                ? new SolidColorBrush(isDark ? pal.End : pal.Start)
                : fg;

            var val = new TextBlock
            {
                Text = row.DisplayText,
                FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas, Segoe UI"),
                FontWeight = FontWeights.SemiBold,
                FontSize = fontSize,
                Foreground = valueBrush,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Effect = CreateTextShadow()
            };
            DockPanel.SetDock(val, Dock.Right);
            content.Children.Add(val);

            rowGrid.Children.Add(content);
            rowBorder.Child = rowGrid;
            MultiRowGrid.Children.Add(rowBorder);
        }
    }

    private static int StatusSeverity(PacingStatus status) => status switch
    {
        PacingStatus.OverPace => 4,
        PacingStatus.NearLimit => 3,
        PacingStatus.OnTrack => 2,
        PacingStatus.UnderPace => 1,
        _ => 0
    };

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            _openPopover(null);
            return;
        }

        DragMove();
        WindowBoundsPersistence.SnapFloatingWidgetToScreenEdges(this);
        WindowBoundsPersistence.SaveFloatingWidgetPosition(this, _settings);
    }

    private void OnMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var menu = new ContextMenu();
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

        var openItem = new MenuItem { Header = "Open Overview" };
        openItem.Click += (_, _) => _openPopover(null);
        menu.Items.Add(openItem);

        // Quick row toggles for multi-metric floating pill
        var metricsSubmenu = new MenuItem { Header = "Visible Metrics" };
        foreach (var key in FloatingMetricKeys.AllOrdered)
        {
            if (key == FloatingMetricKeys.LiteLLM && !_viewModel.LiteLLMEnabled) continue;
            if (key != FloatingMetricKeys.LiteLLM && !_antigravityViewModel.IsEnabled) continue;

            var metricKey = key;
            var mi = new MenuItem
            {
                Header = FloatingMetricKeys.DisplayName(metricKey),
                IsCheckable = true,
                IsChecked = _viewModel.FloatingWidgetMetrics.Contains(metricKey),
                StaysOpenOnClick = true
            };
            mi.Click += (_, _) => _viewModel.SetFloatingWidgetMetricEnabled(metricKey, mi.IsChecked);
            metricsSubmenu.Items.Add(mi);
        }

        if (metricsSubmenu.Items.Count > 0)
        {
            menu.Items.Add(metricsSubmenu);
        }

        var topmostItem = new MenuItem
        {
            Header = "Always on Top",
            IsCheckable = true,
            IsChecked = _viewModel.FloatingWidgetTopmost
        };
        topmostItem.Click += (_, _) => _viewModel.FloatingWidgetTopmost = topmostItem.IsChecked;
        menu.Items.Add(topmostItem);

        // Live inline 0%-100% Opacity slider
        var initialPct = Math.Round(_viewModel.FloatingWidgetOpacity * 100.0);
        var opacityLabel = new TextBlock
        {
            Text = $"Opacity: {initialPct.ToString("F0", CultureInfo.InvariantCulture)}%",
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 4)
        };
        var opacitySlider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            Value = initialPct,
            Width = 152,
            IsMoveToPointEnabled = true
        };
        opacitySlider.ValueChanged += (_, args) =>
        {
            var pct = Math.Round(args.NewValue);
            opacityLabel.Text = $"Opacity: {pct.ToString("F0", CultureInfo.InvariantCulture)}%";
            _viewModel.FloatingWidgetOpacity = pct / 100.0;
        };

        var sliderPanel = new StackPanel { Margin = new Thickness(6, 4, 6, 4) };
        sliderPanel.Children.Add(opacityLabel);
        sliderPanel.Children.Add(opacitySlider);

        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem
        {
            Header = sliderPanel,
            StaysOpenOnClick = true
        });
        menu.Items.Add(new Separator());

        var resetSizeItem = new MenuItem { Header = "Reset Size" };
        resetSizeItem.Click += (_, _) =>
        {
            Width = WindowBoundsPersistence.DefaultFloatingWidgetWidth;
            Height = WindowBoundsPersistence.DefaultFloatingWidgetHeight;
            WindowBoundsPersistence.SnapFloatingWidgetToScreenEdges(this);
            WindowBoundsPersistence.SaveFloatingWidgetPosition(this, _settings);
        };
        menu.Items.Add(resetSizeItem);

        var hideItem = new MenuItem { Header = "Hide Floating Widget" };
        hideItem.Click += (_, _) => _viewModel.FloatingWidgetEnabled = false;
        menu.Items.Add(hideItem);

        menu.IsOpen = true;
    }

    private static StatusPalette GetPalette(PacingStatus status) => status switch
    {
        PacingStatus.UnderPace => new StatusPalette(
            Start: MediaColor.FromRgb(5, 150, 105),    // Emerald 600
            Mid: MediaColor.FromRgb(16, 185, 129),     // Emerald 500
            End: MediaColor.FromRgb(52, 211, 153),     // Emerald 400
            Glow: MediaColor.FromRgb(110, 231, 183)),  // Emerald 300

        PacingStatus.OnTrack => new StatusPalette(
            Start: MediaColor.FromRgb(180, 83, 9),     // Amber 700
            Mid: MediaColor.FromRgb(234, 179, 8),      // Yellow 500
            End: MediaColor.FromRgb(250, 204, 21),     // Yellow 400
            Glow: MediaColor.FromRgb(254, 240, 138)),  // Yellow 200

        PacingStatus.NearLimit => new StatusPalette(
            Start: MediaColor.FromRgb(217, 119, 6),    // Amber 600
            Mid: MediaColor.FromRgb(249, 115, 22),     // Orange 500
            End: MediaColor.FromRgb(251, 146, 60),     // Orange 400
            Glow: MediaColor.FromRgb(253, 186, 116)),  // Orange 300

        PacingStatus.OverPace => new StatusPalette(
            Start: MediaColor.FromRgb(190, 18, 60),    // Rose 700
            Mid: MediaColor.FromRgb(244, 63, 94),      // Rose 500
            End: MediaColor.FromRgb(251, 113, 133),    // Rose 400
            Glow: MediaColor.FromRgb(253, 164, 175)),  // Rose 300

        _ => new StatusPalette(
            Start: MediaColor.FromRgb(71, 85, 105),    // Slate 600
            Mid: MediaColor.FromRgb(100, 116, 139),    // Slate 500
            End: MediaColor.FromRgb(148, 163, 184),    // Slate 400
            Glow: MediaColor.FromRgb(203, 213, 225))   // Slate 300
    };

    private static MediaColor BlendColor(MediaColor baseColor, MediaColor tint, double amount) =>
        MediaColor.FromRgb(
            (byte)Math.Clamp(baseColor.R + (tint.R - baseColor.R) * amount, 0, 255),
            (byte)Math.Clamp(baseColor.G + (tint.G - baseColor.G) * amount, 0, 255),
            (byte)Math.Clamp(baseColor.B + (tint.B - baseColor.B) * amount, 0, 255));

    private sealed record StatusPalette(MediaColor Start, MediaColor Mid, MediaColor End, MediaColor Glow);

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private static int GetWindowLong(IntPtr hWnd, int nIndex) =>
        IntPtr.Size == 8 ? (int)GetWindowLongPtr64(hWnd, nIndex) : GetWindowLong32(hWnd, nIndex);

    private static int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong) =>
        IntPtr.Size == 8 ? (int)SetWindowLongPtr64(hWnd, nIndex, new IntPtr(dwNewLong)) : SetWindowLong32(hWnd, nIndex, dwNewLong);
}
