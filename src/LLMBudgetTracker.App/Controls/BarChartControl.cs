using System.Globalization;
using System.Windows.Input;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using SkiaSharp.Views.WPF;

namespace LLMBudgetTracker.App.Controls;

public sealed record BarChartSeries(string Name, SKColor Color, IReadOnlyList<double> Values);

/// <summary>
/// Reusable SkiaSharp stacked/single-series column chart with Fluent Light/Dark styling,
/// horizontal gridlines, optional legend, and interactive hover tooltips.
/// </summary>
public sealed class BarChartControl : SKElement
{
    private static readonly SKTypeface RegularTypeface = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Normal);
    private static readonly SKTypeface SemiBoldTypeface = SKTypeface.FromFamilyName(
        "Segoe UI",
        new SKFontStyle(SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright));

    private IReadOnlyList<string> _labels = [];
    private IReadOnlyList<BarChartSeries> _series = [];
    private Func<double, double, string> _yLabeler = (v, _) => Math.Round(v).ToString("F0", CultureInfo.InvariantCulture);
    private Func<int, string>? _tooltipBuilder;
    private float _maxBarWidth = 22f;
    private bool _isDarkTheme = true;

    private int? _hoveredIndex;
    private SKRect _lastPlotRect;

    public BarChartControl()
    {
        Height = 175;
        SizeChanged += (_, _) => InvalidateVisual();
        MouseMove += OnMouseMove;
        MouseLeave += (_, _) => SetHoveredIndex(null);
    }

    public void Update(
        IReadOnlyList<string> labels,
        IReadOnlyList<BarChartSeries> series,
        bool isDarkTheme,
        Func<double, double, string>? yLabeler = null,
        Func<int, string>? tooltipBuilder = null,
        float maxBarWidth = 22f)
    {
        _labels = labels;
        _series = series;
        _isDarkTheme = isDarkTheme;
        _yLabeler = yLabeler ?? ((v, _) => Math.Round(v).ToString("F0", CultureInfo.InvariantCulture));
        _tooltipBuilder = tooltipBuilder;
        _maxBarWidth = maxBarWidth;

        if (_hoveredIndex is >= 0 && _hoveredIndex >= _labels.Count)
        {
            _hoveredIndex = null;
        }

        InvalidateVisual();
    }

    private void OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_labels.Count == 0 || _lastPlotRect.Width <= 0)
        {
            SetHoveredIndex(null);
            return;
        }

        var pos = e.GetPosition(this);
        if (pos.X < _lastPlotRect.Left || pos.X > _lastPlotRect.Right ||
            pos.Y < _lastPlotRect.Top || pos.Y > _lastPlotRect.Bottom)
        {
            SetHoveredIndex(null);
            return;
        }

        var slotWidth = _lastPlotRect.Width / _labels.Count;
        var idx = Math.Clamp((int)Math.Floor((pos.X - _lastPlotRect.Left) / slotWidth), 0, _labels.Count - 1);
        SetHoveredIndex(idx);
    }

    private void SetHoveredIndex(int? idx)
    {
        if (_hoveredIndex == idx) return;
        _hoveredIndex = idx;
        InvalidateVisual();
    }

    protected override void OnPaintSurface(SKPaintSurfaceEventArgs e)
    {
        base.OnPaintSurface(e);
        var canvas = e.Surface.Canvas;
        canvas.Clear(SKColors.Transparent);

        if (ActualWidth <= 20 || ActualHeight <= 20 || _labels.Count == 0 || _series.Count == 0)
        {
            return;
        }

        var scaleX = (float)(e.Info.Width / ActualWidth);
        var scaleY = (float)(e.Info.Height / ActualHeight);
        canvas.Save();
        canvas.Scale(scaleX, scaleY);

        var width = (float)ActualWidth;
        var height = (float)ActualHeight;
        var showLegend = _series.Count > 1;
        var legendHeight = showLegend ? 18f : 0f;

        const float leftPad = 46f;
        const float rightPad = 10f;
        const float topPad = 14f;
        var bottomPad = 22f + legendHeight;

        var plot = new SKRect(leftPad, topPad, Math.Max(leftPad + 10f, width - rightPad), Math.Max(topPad + 10f, height - bottomPad));
        _lastPlotRect = plot;

        var maxSum = 0.0;
        for (var i = 0; i < _labels.Count; i++)
        {
            var sum = 0.0;
            foreach (var s in _series)
            {
                if (i < s.Values.Count && s.Values[i] > 0)
                {
                    sum += s.Values[i];
                }
            }

            if (sum > maxSum) maxSum = sum;
        }

        var yMax = NiceCeiling(Math.Max(maxSum * 1.08, 1.0));
        var axisTextColor = _isDarkTheme ? new SKColor(168, 175, 188) : new SKColor(95, 106, 122);
        var gridColor = _isDarkTheme ? new SKColor(255, 255, 255, 16) : new SKColor(0, 0, 0, 14);

        using var axisFont = new SKFont(RegularTypeface, 10f) { Edging = SKFontEdging.Antialias };
        DrawYAxis(canvas, plot, yMax, axisFont, axisTextColor, gridColor);
        DrawBars(canvas, plot, yMax);
        DrawXAxis(canvas, plot, axisFont, axisTextColor);

        if (showLegend)
        {
            DrawLegend(canvas, plot.Left, height - 6f, axisFont, axisTextColor);
        }

        if (_hoveredIndex is { } hoverIdx && hoverIdx >= 0 && hoverIdx < _labels.Count)
        {
            DrawHoverOverlay(canvas, plot, hoverIdx);
        }

        canvas.Restore();
    }

    private void DrawYAxis(SKCanvas canvas, SKRect plot, double yMax, SKFont font, SKColor textColor, SKColor gridColor)
    {
        using var textPaint = new SKPaint { Color = textColor, IsAntialias = true };
        using var gridPaint = new SKPaint { Color = gridColor, StrokeWidth = 1f, IsAntialias = false };

        foreach (var frac in new[] { 0.0, 0.5, 1.0 })
        {
            var val = yMax * frac;
            var y = plot.Bottom - (float)(frac * plot.Height);
            if (frac > 0)
            {
                canvas.DrawLine(plot.Left, y, plot.Right, y, gridPaint);
            }

            var label = _yLabeler(val, yMax);
            font.MeasureText(label, out var bounds);
            var labelX = Math.Max(2f, plot.Left - 8f - bounds.Width);
            var labelY = Math.Clamp(y - bounds.MidY, plot.Top + 6f, plot.Bottom);
            canvas.DrawText(label, labelX, labelY, SKTextAlign.Left, font, textPaint);
        }
    }

    private void DrawBars(SKCanvas canvas, SKRect plot, double yMax)
    {
        var count = _labels.Count;
        var slotWidth = plot.Width / count;
        var barWidth = Math.Clamp(slotWidth * 0.68f, 3f, _maxBarWidth);

        for (var i = 0; i < count; i++)
        {
            var cx = plot.Left + (i + 0.5f) * slotWidth;
            var left = cx - barWidth / 2f;
            var right = cx + barWidth / 2f;
            var currentBottom = plot.Bottom;

            var active = new List<(double Value, SKColor Color)>();
            foreach (var s in _series)
            {
                var v = i < s.Values.Count ? s.Values[i] : 0.0;
                if (v > 0) active.Add((v, s.Color));
            }

            for (var a = 0; a < active.Count; a++)
            {
                var (val, color) = active[a];
                var h = Math.Max(1.5f, (float)(Math.Min(val, yMax) / yMax) * plot.Height);
                var top = Math.Max(plot.Top, currentBottom - h);
                var rect = new SKRect(left, top, right, currentBottom);

                using var paint = new SKPaint { Style = SKPaintStyle.Fill, Color = color, IsAntialias = true };
                if (a == active.Count - 1)
                {
                    var r = Math.Min(2.5f, Math.Min(rect.Width / 2f, rect.Height / 2f));
                    using var rrect = new SKRoundRect();
                    rrect.SetRectRadii(rect, [new SKPoint(r, r), new SKPoint(r, r), SKPoint.Empty, SKPoint.Empty]);
                    canvas.DrawRoundRect(rrect, paint);
                }
                else
                {
                    canvas.DrawRect(rect, paint);
                }

                currentBottom = top;
            }
        }
    }

    private void DrawXAxis(SKCanvas canvas, SKRect plot, SKFont font, SKColor textColor)
    {
        var count = _labels.Count;
        using var textPaint = new SKPaint { Color = textColor, IsAntialias = true };
        var slotWidth = plot.Width / count;
        var maxTicks = Math.Max(2, (int)(plot.Width / 58f));
        var step = Math.Max(1, (int)Math.Ceiling((double)count / maxTicks));
        var labelY = plot.Bottom + 14f;
        var lastRight = float.NegativeInfinity;

        for (var i = 0; i < count; i += step)
        {
            DrawTick(i);
        }

        if ((count - 1) % step != 0)
        {
            DrawTick(count - 1);
        }

        void DrawTick(int idx)
        {
            var label = _labels[idx];
            font.MeasureText(label, out var bounds);
            var cx = plot.Left + (idx + 0.5f) * slotWidth;
            var x = Math.Clamp(cx - bounds.Width / 2f, plot.Left, plot.Right - bounds.Width);
            if (x < lastRight + 8f) return;

            canvas.DrawText(label, x, labelY, SKTextAlign.Left, font, textPaint);
            lastRight = x + bounds.Width;
        }
    }

    private void DrawLegend(SKCanvas canvas, float startX, float baselineY, SKFont font, SKColor textColor)
    {
        using var textPaint = new SKPaint { Color = textColor, IsAntialias = true };
        var x = startX;
        foreach (var s in _series)
        {
            using var dotPaint = new SKPaint { Style = SKPaintStyle.Fill, Color = s.Color, IsAntialias = true };
            canvas.DrawCircle(x + 3.5f, baselineY - 3.5f, 3.5f, dotPaint);
            x += 11f;
            font.MeasureText(s.Name, out var bounds);
            canvas.DrawText(s.Name, x, baselineY, SKTextAlign.Left, font, textPaint);
            x += bounds.Width + 12f;
        }
    }

    private void DrawHoverOverlay(SKCanvas canvas, SKRect plot, int hoverIdx)
    {
        var slotWidth = plot.Width / _labels.Count;
        var cx = plot.Left + (hoverIdx + 0.5f) * slotWidth;

        using (var rulePaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1f,
            Color = _isDarkTheme ? new SKColor(255, 255, 255, 85) : new SKColor(0, 0, 0, 75),
            IsAntialias = false
        })
        {
            canvas.DrawLine(cx, plot.Top, cx, plot.Bottom, rulePaint);
        }

        string pillText;
        if (_tooltipBuilder is not null)
        {
            pillText = _tooltipBuilder(hoverIdx);
        }
        else
        {
            var total = _series.Sum(s => hoverIdx < s.Values.Count ? s.Values[hoverIdx] : 0.0);
            pillText = $"{_labels[hoverIdx]}  {_yLabeler(total, total)}";
        }

        using var pillFont = new SKFont(SemiBoldTypeface, 10.5f) { Edging = SKFontEdging.Antialias };
        pillFont.MeasureText(pillText, out var bounds);

        const float padX = 7f;
        const float padY = 4f;
        var pillW = bounds.Width + padX * 2f;
        var pillH = bounds.Height + padY * 2f;
        var pillX = Math.Clamp(cx - pillW / 2f, plot.Left + 2f, plot.Right - pillW - 2f);
        var pillY = Math.Max(1f, plot.Top + 2f);
        var pillRect = new SKRect(pillX, pillY, pillX + pillW, pillY + pillH);

        using (var bgPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            Color = _isDarkTheme ? new SKColor(32, 34, 38, 240) : new SKColor(255, 255, 255, 245),
            IsAntialias = true
        })
        {
            canvas.DrawRoundRect(pillRect, 5f, 5f, bgPaint);
        }

        using (var borderPaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1f,
            Color = _isDarkTheme ? new SKColor(255, 255, 255, 55) : new SKColor(0, 0, 0, 45),
            IsAntialias = true
        })
        {
            canvas.DrawRoundRect(pillRect, 5f, 5f, borderPaint);
        }

        using var textPaint = new SKPaint
        {
            Color = _isDarkTheme ? SKColors.White : new SKColor(20, 20, 20),
            IsAntialias = true
        };
        canvas.DrawText(pillText, pillRect.MidX - bounds.MidX, pillRect.MidY - bounds.MidY, SKTextAlign.Left, pillFont, textPaint);
    }

    private static double NiceCeiling(double value)
    {
        if (value <= 0) return 1.0;
        var exp = Math.Floor(Math.Log10(value));
        var magnitude = Math.Pow(10, exp);
        var normalized = value / magnitude;
        var nice = normalized switch
        {
            <= 1.0 => 1.0,
            <= 2.0 => 2.0,
            <= 2.5 => 2.5,
            <= 4.0 => 4.0,
            <= 5.0 => 5.0,
            <= 6.0 => 6.0,
            <= 8.0 => 8.0,
            _ => 10.0
        };
        return nice * magnitude;
    }
}
