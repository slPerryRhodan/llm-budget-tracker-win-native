using System.Globalization;
using System.Windows.Input;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using SkiaSharp.Views.WPF;

namespace LLMBudgetTracker.App.Controls;

public readonly record struct TimePercentPoint(DateTime LocalTime, double Percent);

public sealed record QuotaTrendSeries(string Name, SKColor Color, IReadOnlyList<TimePercentPoint> Points);

/// <summary>
/// Lightweight SkiaSharp 0–100% time-series line chart for Antigravity quota trends,
/// replacing LiveChartsCore with Fluent theme styling and smooth hover inspection.
/// </summary>
public sealed class QuotaTrendChartControl : SKElement
{
    private static readonly SKTypeface RegularTypeface = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Normal);
    private static readonly SKTypeface SemiBoldTypeface = SKTypeface.FromFamilyName(
        "Segoe UI",
        new SKFontStyle(SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright));

    private IReadOnlyList<QuotaTrendSeries> _series = [];
    private string _timeFormat = "HH:mm";
    private bool _showPoints;
    private bool _showLegend;
    private bool _isDarkTheme = true;

    private DateTime _minTime;
    private DateTime _maxTime;
    private SKRect _lastPlotRect;
    private float? _hoverX;

    public QuotaTrendChartControl()
    {
        Height = 140;
        SizeChanged += (_, _) => InvalidateVisual();
        MouseMove += OnMouseMove;
        MouseLeave += (_, _) => SetHoverX(null);
    }

    public void Update(
        IReadOnlyList<QuotaTrendSeries> series,
        bool isDarkTheme,
        string timeFormat = "HH:mm",
        bool showPoints = false,
        bool showLegend = false)
    {
        _series = series;
        _isDarkTheme = isDarkTheme;
        _timeFormat = timeFormat;
        _showPoints = showPoints;
        _showLegend = showLegend;

        var allTimes = _series.SelectMany(s => s.Points).Select(p => p.LocalTime).ToList();
        if (allTimes.Count >= 2)
        {
            _minTime = allTimes.Min();
            _maxTime = allTimes.Max();
            if (_maxTime <= _minTime)
            {
                _maxTime = _minTime.AddMinutes(1);
            }
        }

        InvalidateVisual();
    }

    private void OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_series.Count == 0 || _lastPlotRect.Width <= 0)
        {
            SetHoverX(null);
            return;
        }

        var pos = e.GetPosition(this);
        if (pos.X < _lastPlotRect.Left || pos.X > _lastPlotRect.Right ||
            pos.Y < _lastPlotRect.Top || pos.Y > _lastPlotRect.Bottom)
        {
            SetHoverX(null);
            return;
        }

        SetHoverX((float)pos.X);
    }

    private void SetHoverX(float? x)
    {
        if (_hoverX == x) return;
        _hoverX = x;
        InvalidateVisual();
    }

    protected override void OnPaintSurface(SKPaintSurfaceEventArgs e)
    {
        base.OnPaintSurface(e);
        var canvas = e.Surface.Canvas;
        canvas.Clear(SKColors.Transparent);

        if (ActualWidth <= 20 || ActualHeight <= 20 || _series.Count == 0 || _maxTime <= _minTime)
        {
            return;
        }

        var scaleX = (float)(e.Info.Width / ActualWidth);
        var scaleY = (float)(e.Info.Height / ActualHeight);
        canvas.Save();
        canvas.Scale(scaleX, scaleY);

        var width = (float)ActualWidth;
        var height = (float)ActualHeight;
        var legendHeight = _showLegend ? 18f : 0f;

        const float leftPad = 36f;
        const float rightPad = 10f;
        const float topPad = 12f;
        var bottomPad = 20f + legendHeight;

        var plot = new SKRect(leftPad, topPad, Math.Max(leftPad + 10f, width - rightPad), Math.Max(topPad + 10f, height - bottomPad));
        _lastPlotRect = plot;

        var axisTextColor = _isDarkTheme ? new SKColor(168, 175, 188) : new SKColor(95, 106, 122);
        var gridColor = _isDarkTheme ? new SKColor(255, 255, 255, 16) : new SKColor(0, 0, 0, 14);
        using var axisFont = new SKFont(RegularTypeface, 10f) { Edging = SKFontEdging.Antialias };

        DrawYAxis(canvas, plot, axisFont, axisTextColor, gridColor);
        DrawXAxis(canvas, plot, axisFont, axisTextColor);
        DrawSeries(canvas, plot);

        if (_showLegend)
        {
            DrawLegend(canvas, plot.Left, height - 6f, axisFont, axisTextColor);
        }

        if (_hoverX is float hx)
        {
            DrawHoverOverlay(canvas, plot, hx);
        }

        canvas.Restore();
    }

    private float TimeToX(DateTime time, SKRect plot)
    {
        var totalTicks = (_maxTime - _minTime).Ticks;
        if (totalTicks <= 0) return plot.Left;
        var frac = Math.Clamp((double)(time - _minTime).Ticks / totalTicks, 0.0, 1.0);
        return plot.Left + (float)(frac * plot.Width);
    }

    private static float PercentToY(double pct, SKRect plot)
    {
        var clamped = Math.Clamp(pct, 0.0, 100.0);
        return plot.Bottom - (float)(clamped / 100.0) * plot.Height;
    }

    private static void DrawYAxis(SKCanvas canvas, SKRect plot, SKFont font, SKColor textColor, SKColor gridColor)
    {
        using var textPaint = new SKPaint { Color = textColor, IsAntialias = true };
        using var gridPaint = new SKPaint { Color = gridColor, StrokeWidth = 1f, IsAntialias = false };

        foreach (var pct in new[] { 0.0, 50.0, 100.0 })
        {
            var y = PercentToY(pct, plot);
            if (pct > 0)
            {
                canvas.DrawLine(plot.Left, y, plot.Right, y, gridPaint);
            }

            var label = $"{pct.ToString("F0", CultureInfo.InvariantCulture)}%";
            font.MeasureText(label, out var bounds);
            var labelX = Math.Max(2f, plot.Left - 6f - bounds.Width);
            var labelY = Math.Clamp(y - bounds.MidY, plot.Top + 6f, plot.Bottom);
            canvas.DrawText(label, labelX, labelY, SKTextAlign.Left, font, textPaint);
        }
    }

    private void DrawXAxis(SKCanvas canvas, SKRect plot, SKFont font, SKColor textColor)
    {
        using var textPaint = new SKPaint { Color = textColor, IsAntialias = true };
        var tickCount = Math.Clamp((int)(plot.Width / 76f), 2, 5);
        var labelY = plot.Bottom + 14f;
        var spanTicks = (_maxTime - _minTime).Ticks;
        var lastRight = float.NegativeInfinity;

        for (var i = 0; i < tickCount; i++)
        {
            var frac = tickCount == 1 ? 0.0 : (double)i / (tickCount - 1);
            var dt = _minTime.AddTicks((long)(spanTicks * frac));
            var label = dt.ToString(_timeFormat, CultureInfo.InvariantCulture);
            font.MeasureText(label, out var bounds);
            var cx = plot.Left + (float)(frac * plot.Width);
            var x = Math.Clamp(cx - bounds.Width / 2f, plot.Left, plot.Right - bounds.Width);
            if (x < lastRight + 8f) continue;

            canvas.DrawText(label, x, labelY, SKTextAlign.Left, font, textPaint);
            lastRight = x + bounds.Width;
        }
    }

    private void DrawSeries(SKCanvas canvas, SKRect plot)
    {
        foreach (var s in _series)
        {
            if (s.Points.Count < 2) continue;

            using var linePaint = new SKPaint
            {
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 2f,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round,
                Color = s.Color,
                IsAntialias = true
            };

            using var path = new SKPath();
            for (var i = 0; i < s.Points.Count; i++)
            {
                var x = TimeToX(s.Points[i].LocalTime, plot);
                var y = PercentToY(s.Points[i].Percent, plot);
                if (i == 0) path.MoveTo(x, y);
                else path.LineTo(x, y);
            }

            canvas.DrawPath(path, linePaint);

            if (_showPoints && s.Points.Count <= 60)
            {
                using var dotPaint = new SKPaint { Style = SKPaintStyle.Fill, Color = s.Color, IsAntialias = true };
                foreach (var pt in s.Points)
                {
                    canvas.DrawCircle(TimeToX(pt.LocalTime, plot), PercentToY(pt.Percent, plot), 2.5f, dotPaint);
                }
            }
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

    private void DrawHoverOverlay(SKCanvas canvas, SKRect plot, float hoverX)
    {
        var frac = Math.Clamp((hoverX - plot.Left) / plot.Width, 0.0, 1.0);
        var hoverTime = _minTime.AddTicks((long)((_maxTime - _minTime).Ticks * frac));

        var parts = new List<string> { hoverTime.ToString(_timeFormat, CultureInfo.InvariantCulture) };
        float snapX = hoverX;
        var snapped = false;

        foreach (var s in _series)
        {
            if (s.Points.Count == 0) continue;
            var nearest = s.Points.OrderBy(p => Math.Abs((p.LocalTime - hoverTime).Ticks)).First();
            if (!snapped)
            {
                snapX = TimeToX(nearest.LocalTime, plot);
                parts[0] = nearest.LocalTime.ToString(_timeFormat, CultureInfo.InvariantCulture);
                snapped = true;
            }

            var ptX = TimeToX(nearest.LocalTime, plot);
            var ptY = PercentToY(nearest.Percent, plot);
            using var dotPaint = new SKPaint { Style = SKPaintStyle.Fill, Color = s.Color, IsAntialias = true };
            canvas.DrawCircle(ptX, ptY, 3.5f, dotPaint);
            parts.Add($"{s.Name}: {nearest.Percent.ToString("F0", CultureInfo.InvariantCulture)}%");
        }

        using (var rulePaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1f,
            Color = _isDarkTheme ? new SKColor(255, 255, 255, 85) : new SKColor(0, 0, 0, 75),
            IsAntialias = false
        })
        {
            canvas.DrawLine(snapX, plot.Top, snapX, plot.Bottom, rulePaint);
        }

        var pillText = string.Join(" · ", parts);
        using var pillFont = new SKFont(SemiBoldTypeface, 10f) { Edging = SKFontEdging.Antialias };
        pillFont.MeasureText(pillText, out var bounds);

        const float padX = 7f;
        const float padY = 4f;
        var pillW = bounds.Width + padX * 2f;
        var pillH = bounds.Height + padY * 2f;
        var pillX = Math.Clamp(snapX - pillW / 2f, plot.Left + 2f, plot.Right - pillW - 2f);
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
}
