using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using LLMBudgetTracker.Core.Models;
using MediaColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;
using WpfSize = System.Windows.Size;

namespace LLMBudgetTracker.App.Views;

/// <summary>
/// Context passed into an <see cref="IWidgetLayoutRenderer"/> to construct the metric items
/// cleanly for either Floating or Taskbar-Docked presentation.
/// </summary>
public sealed record WidgetRenderContext(
    IReadOnlyList<FloatingWidgetRow> Rows,
    MenuBarIconStyle IconStyle,
    MenuBarLinePosition LinePosition,
    bool IsDark,
    bool IsNativeTaskbarBlend,
    double InnerWidth,
    double InnerHeight,
    double InnerRadius);

/// <summary>
/// Lightweight layout abstraction so additional floating or docked layouts can be plugged in
/// without coupling geometry math or card rendering into FloatingWidgetWindow.
/// </summary>
public interface IWidgetLayoutRenderer
{
    double MeasurePreferredDockedWidth(IReadOnlyList<FloatingWidgetRow> rows, double taskbarHeightDip, MenuBarIconStyle iconStyle);
    UIElement BuildContent(WidgetRenderContext ctx);
}

public static class WidgetLayoutFactory
{
    private static readonly IWidgetLayoutRenderer HorizontalStrip = new HorizontalStripWidgetLayout();
    private static readonly IWidgetLayoutRenderer CompactStack = new CompactStackWidgetLayout();
    private static readonly IWidgetLayoutRenderer VerticalStack = new VerticalStackWidgetLayout();

    public static IWidgetLayoutRenderer Resolve(
        bool isDocked,
        TaskbarWidgetLayoutMode dockedLayoutMode,
        FloatingWidgetLayoutMode floatingLayoutMode = FloatingWidgetLayoutMode.VerticalStack)
    {
        if (!isDocked)
        {
            return floatingLayoutMode switch
            {
                FloatingWidgetLayoutMode.HorizontalStrip => HorizontalStrip,
                _ => VerticalStack
            };
        }

        return dockedLayoutMode switch
        {
            TaskbarWidgetLayoutMode.CompactStack => CompactStack,
            _ => HorizontalStrip
        };
    }

    public static double MeasureHorizontalStripWidth(IReadOnlyList<FloatingWidgetRow> rows, MenuBarIconStyle iconStyle) =>
        HorizontalStrip.MeasurePreferredDockedWidth(rows, taskbarHeightDip: 28.0, iconStyle);
}

/// <summary>
/// Docked layout: arranges 1..N metrics side-by-side in a clean horizontal strip along the taskbar.
/// </summary>
public sealed class HorizontalStripWidgetLayout : IWidgetLayoutRenderer
{
    private const double CellGap = 4.0;

    public double MeasurePreferredDockedWidth(IReadOnlyList<FloatingWidgetRow> rows, double taskbarHeightDip, MenuBarIconStyle iconStyle)
    {
        var count = Math.Max(1, rows.Count);
        var perCell = count == 1
            ? (iconStyle is MenuBarIconStyle.Ring ? 116.0 : 108.0)
            : (iconStyle is MenuBarIconStyle.Ring ? 98.0 : 88.0);
        return Math.Clamp(count * perCell + (count - 1) * CellGap + 6.0, 96.0, 680.0);
    }

    public UIElement BuildContent(WidgetRenderContext ctx)
    {
        var count = Math.Max(1, ctx.Rows.Count);
        var grid = new UniformGrid
        {
            Rows = 1,
            Columns = count
        };

        var cellWidth = Math.Max(28.0, (ctx.InnerWidth - Math.Max(0, count - 1) * CellGap) / count);
        var cellHeight = Math.Max(18.0, ctx.InnerHeight);
        var showShortLabel = count > 1 || ctx.Rows[0].Provider == ProviderKind.Antigravity;

        for (var i = 0; i < count; i++)
        {
            var margin = new Thickness(i == 0 ? 0 : CellGap / 2.0, 0, i == count - 1 ? 0 : CellGap / 2.0, 0);
            var card = WidgetMetricCardBuilder.BuildCell(
                ctx.Rows[i],
                ctx,
                cellWidth,
                cellHeight,
                ctx.InnerRadius,
                showShortLabel: showShortLabel,
                compactTypography: count > 1);
            card.Margin = margin;
            grid.Children.Add(card);
        }

        return grid;
    }
}

/// <summary>
/// Docked layout: fits up to 2 slim stacked rows inside the ~48px taskbar height
/// (1 row for 1 metric, 2x1 for 2 metrics, 2x2 for 3-4 metrics, 3x2 for 5 metrics).
/// </summary>
public sealed class CompactStackWidgetLayout : IWidgetLayoutRenderer
{
    private const double ColGap = 4.0;
    private const double RowGap = 2.0;

    public double MeasurePreferredDockedWidth(IReadOnlyList<FloatingWidgetRow> rows, double taskbarHeightDip, MenuBarIconStyle iconStyle)
    {
        var count = Math.Max(1, rows.Count);
        var cols = count <= 2 ? 1 : (int)Math.Ceiling(count / 2.0);
        var perCol = count == 1 ? 112.0 : (cols == 1 ? 124.0 : 96.0);
        return Math.Clamp(cols * perCol + Math.Max(0, cols - 1) * ColGap + 6.0, 96.0, 440.0);
    }

    public UIElement BuildContent(WidgetRenderContext ctx)
    {
        var count = Math.Max(1, ctx.Rows.Count);
        var rows = count == 1 ? 1 : 2;
        var cols = (int)Math.Ceiling(count / (double)rows);

        var grid = new UniformGrid
        {
            Rows = rows,
            Columns = cols
        };

        var cellWidth = Math.Max(32.0, (ctx.InnerWidth - Math.Max(0, cols - 1) * ColGap) / cols);
        var cellHeight = Math.Max(14.0, (ctx.InnerHeight - Math.Max(0, rows - 1) * RowGap) / rows);
        var cellRadius = Math.Clamp(ctx.InnerRadius * (rows > 1 ? 0.72 : 1.0), 3.0, 6.0);
        var showShortLabel = count > 1 || ctx.Rows[0].Provider == ProviderKind.Antigravity;

        for (var i = 0; i < count; i++)
        {
            var r = i / cols;
            var c = i % cols;
            var margin = new Thickness(
                c == 0 ? 0 : ColGap / 2.0,
                r == 0 ? 0 : RowGap / 2.0,
                c == cols - 1 ? 0 : ColGap / 2.0,
                r == rows - 1 ? 0 : RowGap / 2.0);

            var card = WidgetMetricCardBuilder.BuildCell(
                ctx.Rows[i],
                ctx,
                cellWidth,
                cellHeight,
                cellRadius,
                showShortLabel: showShortLabel,
                compactTypography: rows > 1);
            card.Margin = margin;
            grid.Children.Add(card);
        }

        return grid;
    }
}

/// <summary>
/// Floating layout: stacks 1..N metrics vertically inside the resizable floating pill.
/// </summary>
public sealed class VerticalStackWidgetLayout : IWidgetLayoutRenderer
{
    private const double RowGap = 2.0;

    public double MeasurePreferredDockedWidth(IReadOnlyList<FloatingWidgetRow> rows, double taskbarHeightDip, MenuBarIconStyle iconStyle) =>
        118.0;

    public UIElement BuildContent(WidgetRenderContext ctx)
    {
        var count = Math.Max(1, ctx.Rows.Count);
        var grid = new UniformGrid
        {
            Columns = 1,
            Rows = count
        };

        var rowHeight = Math.Max(14.0, (ctx.InnerHeight - Math.Max(0, count - 1) * RowGap) / count);
        var rowRadius = Math.Clamp(ctx.InnerRadius * (count > 1 ? 0.78 : 1.0), 3.0, 8.0);
        var showShortLabel = count > 1 || ctx.Rows[0].Provider == ProviderKind.Antigravity;

        for (var i = 0; i < count; i++)
        {
            var card = WidgetMetricCardBuilder.BuildCell(
                ctx.Rows[i],
                ctx,
                ctx.InnerWidth,
                rowHeight,
                rowRadius,
                showShortLabel: showShortLabel,
                compactTypography: count > 1);
            card.Margin = new Thickness(0, i == 0 ? 0 : RowGap / 2.0, 0, i == count - 1 ? 0 : RowGap / 2.0);
            grid.Children.Add(card);
        }

        return grid;
    }
}

/// <summary>
/// Shared visual cell builder ensuring consistent 4-color pacing gradients, glass sheen,
/// leading glow, Ring, Dot, Line, Bar, ColoredText, and TextOnly rendering across all layouts.
/// </summary>
public static class WidgetMetricCardBuilder
{
    private static readonly System.Windows.Media.FontFamily MonoFontFamily = new("Cascadia Mono, Consolas, Segoe UI");
    private static readonly BlurEffect FrozenGlowBlur = Freeze(new BlurEffect { Radius = 7 });
    private static readonly DropShadowEffect FrozenBarTextShadow = Freeze(new DropShadowEffect
    {
        BlurRadius = 4,
        ShadowDepth = 1,
        Direction = 270,
        Opacity = 0.65,
        Color = MediaColor.FromRgb(0, 0, 0)
    });
    private static readonly LinearGradientBrush FrozenBarSheen = Freeze(new LinearGradientBrush
    {
        StartPoint = new WpfPoint(0, 0),
        EndPoint = new WpfPoint(0, 1),
        GradientStops =
        [
            new GradientStop(MediaColor.FromArgb(0x46, 255, 255, 255), 0.0),
            new GradientStop(MediaColor.FromArgb(0x10, 255, 255, 255), 0.65),
            new GradientStop(MediaColor.FromArgb(0x00, 255, 255, 255), 1.0)
        ]
    });

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        if (freezable.CanFreeze)
        {
            freezable.Freeze();
        }

        return freezable;
    }

    public readonly record struct StatusPalette(MediaColor Start, MediaColor Mid, MediaColor End, MediaColor Glow);

    public static StatusPalette GetPalette(PacingStatus status) => status switch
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

    public static MediaColor BlendColor(MediaColor baseColor, MediaColor tint, double amount) =>
        MediaColor.FromRgb(
            (byte)Math.Clamp(baseColor.R + (tint.R - baseColor.R) * amount, 0, 255),
            (byte)Math.Clamp(baseColor.G + (tint.G - baseColor.G) * amount, 0, 255),
            (byte)Math.Clamp(baseColor.B + (tint.B - baseColor.B) * amount, 0, 255));

    public static Border BuildCell(
        FloatingWidgetRow row,
        WidgetRenderContext ctx,
        double cellWidth,
        double cellHeight,
        double cornerRadius,
        bool showShortLabel,
        bool compactTypography)
    {
        var isDark = ctx.IsDark;
        var pal = GetPalette(row.PacingStatus);
        var progress = Math.Clamp(row.Progress, 0.0, 1.0);
        var fillRadius = Math.Max(2.0, cornerRadius - 0.5);

        var fillGrad = Freeze(new LinearGradientBrush
        {
            StartPoint = new WpfPoint(0, 0.5),
            EndPoint = new WpfPoint(1, 0.5),
            GradientStops =
            [
                new GradientStop(pal.Start, 0.0),
                new GradientStop(pal.Mid, 0.55),
                new GradientStop(pal.End, 1.0)
            ]
        });

        var trackBrush = Freeze(new SolidColorBrush(isDark
            ? MediaColor.FromArgb(ctx.IsNativeTaskbarBlend ? (byte)30 : (byte)34, 255, 255, 255)
            : MediaColor.FromArgb(ctx.IsNativeTaskbarBlend ? (byte)22 : (byte)24, 15, 23, 42)));

        System.Windows.Media.Brush cellBackground;
        if (ctx.IsNativeTaskbarBlend)
        {
            // Keep Native Taskbar Blend sleek and unobtrusive; only Bar uses a subtle track pill.
            cellBackground = ctx.IconStyle == MenuBarIconStyle.Bar
                ? trackBrush
                : System.Windows.Media.Brushes.Transparent;
        }
        else if (ctx.IconStyle is MenuBarIconStyle.Bar or MenuBarIconStyle.Line && ctx.Rows.Count > 1)
        {
            var tintStart = isDark
                ? BlendColor(MediaColor.FromRgb(30, 35, 43), pal.Mid, 0.18)
                : BlendColor(MediaColor.FromRgb(235, 240, 247), pal.Mid, 0.14);
            var tintEnd = isDark
                ? MediaColor.FromRgb(26, 30, 38)
                : MediaColor.FromRgb(226, 232, 240);
            cellBackground = Freeze(new LinearGradientBrush
            {
                StartPoint = new WpfPoint(0, 0.5),
                EndPoint = new WpfPoint(1, 0.5),
                GradientStops =
                [
                    new GradientStop(MediaColor.FromArgb(isDark ? (byte)215 : (byte)195, tintStart.R, tintStart.G, tintStart.B), 0.0),
                    new GradientStop(MediaColor.FromArgb(isDark ? (byte)175 : (byte)160, tintEnd.R, tintEnd.G, tintEnd.B), 1.0)
                ]
            });
        }
        else
        {
            cellBackground = ctx.IconStyle == MenuBarIconStyle.Bar
                ? trackBrush
                : System.Windows.Media.Brushes.Transparent;
        }

        var border = new Border
        {
            Background = cellBackground,
            CornerRadius = new CornerRadius(cornerRadius),
            ClipToBounds = true
        };

        var grid = new Grid();
        var fillWidth = Math.Max(0.0, cellWidth * progress);

        switch (ctx.IconStyle)
        {
            case MenuBarIconStyle.Bar:
            {
                if (row.HasProgress && fillWidth > 0.5)
                {
                    var sheen = new Border
                    {
                        VerticalAlignment = VerticalAlignment.Top,
                        Height = Math.Max(3.0, cellHeight * 0.44),
                        Background = FrozenBarSheen
                    };

                    grid.Children.Add(new Border
                    {
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                        Width = fillWidth,
                        CornerRadius = new CornerRadius(fillRadius),
                        ClipToBounds = true,
                        Background = fillGrad,
                        Opacity = isDark ? (ctx.IsNativeTaskbarBlend ? 0.80 : 0.88) : (ctx.IsNativeTaskbarBlend ? 0.42 : 0.50),
                        Child = sheen
                    });

                    if (fillWidth >= 6.0 && progress < 0.995)
                    {
                        grid.Children.Add(new Border
                        {
                            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                            Width = 10,
                            IsHitTestVisible = false,
                            Background = Freeze(new SolidColorBrush(MediaColor.FromArgb(
                                isDark ? (byte)165 : (byte)115,
                                pal.Glow.R,
                                pal.Glow.G,
                                pal.Glow.B))),
                            Margin = new Thickness(Math.Max(0, fillWidth - 5.0), 0, 0, 0),
                            Effect = FrozenGlowBlur
                        });
                    }
                }

                break;
            }

            case MenuBarIconStyle.Line:
            {
                var lineHeight = Math.Clamp(cellHeight * 0.16, 2.0, 4.5);
                var lineRadius = lineHeight / 2.0;
                var align = ctx.LinePosition == MenuBarLinePosition.Above
                    ? VerticalAlignment.Top
                    : VerticalAlignment.Bottom;

                var lineTrack = new Border
                {
                    Background = trackBrush,
                    CornerRadius = new CornerRadius(lineRadius),
                    VerticalAlignment = align,
                    Height = lineHeight,
                    ClipToBounds = true
                };

                if (row.HasProgress && fillWidth > 0.5)
                {
                    var lineGrid = new Grid();
                    lineGrid.Children.Add(new Border
                    {
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                        Width = fillWidth,
                        CornerRadius = new CornerRadius(lineRadius),
                        Background = fillGrad,
                        Opacity = 0.95
                    });

                    if (fillWidth >= 6.0 && progress < 0.995)
                    {
                        lineGrid.Children.Add(new Border
                        {
                            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                            Width = 10,
                            IsHitTestVisible = false,
                            Background = Freeze(new SolidColorBrush(MediaColor.FromArgb(185, pal.Glow.R, pal.Glow.G, pal.Glow.B))),
                            Margin = new Thickness(Math.Max(0, fillWidth - 5.0), 0, 0, 0),
                            Effect = FrozenGlowBlur
                        });
                    }

                    lineTrack.Child = lineGrid;
                }

                grid.Children.Add(lineTrack);
                break;
            }
        }

        // Foreground typography & indicator (Ring / Dot)
        var fontSize = compactTypography
            ? Math.Clamp(cellHeight * 0.52, 8.5, 13.5)
            : Math.Clamp(cellHeight * 0.42, 9.5, 24.0);
        var fg = Freeze(new SolidColorBrush(isDark ? MediaColor.FromRgb(250, 252, 255) : MediaColor.FromRgb(18, 22, 28)));
        var labelFg = Freeze(new SolidColorBrush(isDark ? MediaColor.FromArgb(220, 255, 255, 255) : MediaColor.FromArgb(190, 15, 23, 42)));
        var valueBrush = ctx.IconStyle == MenuBarIconStyle.ColoredText
            ? Freeze(new SolidColorBrush(isDark ? pal.End : pal.Start))
            : fg;

        DropShadowEffect? CreateShadow() => isDark && ctx.IconStyle == MenuBarIconStyle.Bar
            ? FrozenBarTextShadow
            : null;

        FrameworkElement? BuildLeadIndicator()
        {
            if (ctx.IconStyle == MenuBarIconStyle.Ring)
            {
                var ringSize = Math.Clamp(cellHeight * 0.56, 10.0, 22.0);
                var stroke = Math.Clamp(ringSize * 0.17, 1.6, 3.2);
                var diameter = Math.Max(6.0, ringSize - stroke);

                var canvas = new Canvas
                {
                    Width = ringSize,
                    Height = ringSize,
                    Margin = new Thickness(0, 0, 4, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                var trackEllipse = new Ellipse
                {
                    Width = diameter,
                    Height = diameter,
                    Stroke = trackBrush,
                    StrokeThickness = stroke
                };
                Canvas.SetLeft(trackEllipse, stroke / 2.0);
                Canvas.SetTop(trackEllipse, stroke / 2.0);
                canvas.Children.Add(trackEllipse);

                var arcGeometry = CreateRingArcGeometry(ringSize / 2.0, diameter / 2.0, progress);
                if (arcGeometry is not null)
                {
                    canvas.Children.Add(new Path
                    {
                        Stroke = fillGrad,
                        StrokeThickness = stroke,
                        StrokeStartLineCap = PenLineCap.Round,
                        StrokeEndLineCap = PenLineCap.Round,
                        Data = arcGeometry
                    });
                }

                return canvas;
            }

            if (ctx.IconStyle == MenuBarIconStyle.Dot)
            {
                var dotSize = Math.Clamp(cellHeight * 0.30, 5.5, 11.0);
                return new Ellipse
                {
                    Width = dotSize,
                    Height = dotSize,
                    Margin = new Thickness(0, 0, 4, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Fill = fillGrad,
                    Effect = Freeze(new DropShadowEffect
                    {
                        BlurRadius = 6,
                        ShadowDepth = 0,
                        Color = pal.Glow,
                        Opacity = isDark ? 0.85 : 0.45
                    })
                };
            }

            return null;
        }

        if (showShortLabel && ctx.Rows.Count > 1)
        {
            var dock = new DockPanel
            {
                Margin = new Thickness(5, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };

            var leftStack = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            var lead = BuildLeadIndicator();
            if (lead is not null)
            {
                leftStack.Children.Add(lead);
            }

            leftStack.Children.Add(new TextBlock
            {
                Text = row.ShortLabel,
                FontFamily = MonoFontFamily,
                FontWeight = FontWeights.Bold,
                FontSize = Math.Max(8.0, fontSize * 0.86),
                Foreground = labelFg,
                VerticalAlignment = VerticalAlignment.Center,
                Effect = CreateShadow()
            });
            DockPanel.SetDock(leftStack, Dock.Left);
            dock.Children.Add(leftStack);

            var valueBlock = new TextBlock
            {
                Text = row.DisplayText,
                FontFamily = MonoFontFamily,
                FontWeight = FontWeights.SemiBold,
                FontSize = fontSize,
                Foreground = valueBrush,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Effect = CreateShadow()
            };
            DockPanel.SetDock(valueBlock, Dock.Right);
            dock.Children.Add(valueBlock);

            grid.Children.Add(dock);
        }
        else
        {
            var centerStack = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(5, 0, 5, 0),
                IsHitTestVisible = false
            };

            var lead = BuildLeadIndicator();
            if (lead is not null)
            {
                centerStack.Children.Add(lead);
            }

            var displayText = showShortLabel
                ? $"{row.ShortLabel} {row.DisplayText}"
                : row.DisplayText;

            centerStack.Children.Add(new TextBlock
            {
                Text = displayText,
                FontFamily = MonoFontFamily,
                FontWeight = FontWeights.SemiBold,
                FontSize = fontSize,
                Foreground = valueBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Effect = CreateShadow()
            });

            grid.Children.Add(centerStack);
        }

        border.Child = grid;
        return border;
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
}
