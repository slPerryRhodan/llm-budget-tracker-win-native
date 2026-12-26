using System.Globalization;
using System.Windows.Input;
using LLMBudgetTracker.Core.Models;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using SkiaSharp.Views.WPF;

namespace LLMBudgetTracker.App.Controls;

/// <summary>
/// Custom SkiaSharp daily activity chart matching the macOS UnifiedActivityChartView:
/// shaded current billing-period highlight, blue/orange/red overspend bar coloring,
/// dashed green Optimum curve with anchored label, stacked Tokens/Requests modes,
/// fixed Y-scale across model filters, and smooth hover guide + floating pill.
/// </summary>
public sealed class ActivityChartControl : SKElement
{
    private static readonly SKColor BlueBar = new(59, 130, 246);
    private static readonly SKColor OrangeBar = new(249, 115, 22);
    private static readonly SKColor RedBar = new(239, 68, 68);
    private static readonly SKColor GreenAccent = new(34, 197, 94);
    private static readonly SKColor EmeraldBar = new(16, 185, 129);
    private static readonly SKColor AmberBar = new(245, 158, 11);
    private static readonly SKColor PurpleBar = new(168, 85, 247);
    private static readonly SKTypeface RegularTypeface = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Normal);
    private static readonly SKTypeface SemiBoldTypeface = SKTypeface.FromFamilyName(
        "Segoe UI",
        new SKFontStyle(SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright));

    private MetricKind _metric = MetricKind.Spend;
    private List<DaySlot> _slots = [];
    private Dictionary<DateTime, double> _safeByDay = new();
    private List<(DateTime Day, double Amount)> _safePoints = [];
    private DateTime? _periodStartLocalDay;
    private double _allModelsSpendMax;
    private double _allModelsTokenMax;
    private double _allModelsRequestMax;
    private bool _isDarkTheme = true;

    private int? _hoveredIndex;
    private SKRect _lastPlotRect;

    public ActivityChartControl()
    {
        Height = 186;
        SizeChanged += (_, _) => InvalidateVisual();
        MouseMove += OnChartMouseMove;
        MouseLeave += (_, _) => SetHoveredIndex(null);
    }

    public void Update(
        MetricKind metric,
        IReadOnlyList<DailySpendData> dailyActivity,
        string? selectedModel,
        Func<DailySpendData, string?, SpendMetrics> metricsSelector,
        IReadOnlyList<DailySpendAmount> safeSpendLine,
        DateTimeOffset? currentPeriodStart,
        bool isDarkTheme)
    {
        _metric = metric;
        _isDarkTheme = isDarkTheme;
        Height = metric == MetricKind.Spend ? 186 : 204;

        var ordered = dailyActivity
            .OrderBy(d => d.Date, StringComparer.Ordinal)
            .ToList();

        var entryByDay = new Dictionary<DateTime, DailySpendData>();
        foreach (var entry in ordered)
        {
            entryByDay[ParseLocalDay(entry.Date)] = entry;
        }

        _safeByDay = new Dictionary<DateTime, double>();
        _safePoints = [];
        foreach (var pt in safeSpendLine)
        {
            var day = pt.Date.ToLocalTime().Date;
            _safeByDay[day] = pt.Amount;
            _safePoints.Add((day, pt.Amount));
        }

        _periodStartLocalDay = currentPeriodStart?.ToLocalTime().Date;

        // Build a contiguous daily timeline (up to 28 days) so zero-spend days and the
        // Optimum curve align on true calendar days just like SwiftUI Charts.
        var allDays = new List<DateTime>(entryByDay.Keys);
        if (_safePoints.Count > 0)
        {
            allDays.Add(_safePoints[^1].Day);
        }

        var slots = new List<DaySlot>();
        double maxAllSpend = 0;
        double maxAllTokens = 0;
        double maxAllRequests = 0;

        if (allDays.Count > 0)
        {
            var maxDay = allDays.Max();
            var minDay = allDays.Min();
            var windowStart = maxDay.AddDays(-27);
            var startDay = minDay > windowStart ? minDay : windowStart;

            for (var day = startDay; day <= maxDay; day = day.AddDays(1))
            {
                if (entryByDay.TryGetValue(day, out var entry))
                {
                    var filtered = metricsSelector(entry, selectedModel);
                    var total = metricsSelector(entry, null);

                    maxAllSpend = Math.Max(maxAllSpend, total.Spend);
                    maxAllTokens = Math.Max(
                        maxAllTokens,
                        (double)total.PromptTokens + total.CompletionTokens + total.CacheReadInputTokens + total.CacheCreationInputTokens);
                    maxAllRequests = Math.Max(
                        maxAllRequests,
                        (double)total.SuccessfulRequests + total.FailedRequests);

                    slots.Add(new DaySlot(
                        entry.Date,
                        day,
                        filtered.Spend,
                        filtered.PromptTokens,
                        filtered.CompletionTokens,
                        filtered.CacheReadInputTokens,
                        filtered.CacheCreationInputTokens,
                        filtered.SuccessfulRequests,
                        filtered.FailedRequests));
                }
                else
                {
                    slots.Add(new DaySlot(
                        day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        day,
                        0, 0, 0, 0, 0, 0, 0));
                }
            }
        }

        _slots = slots;
        _allModelsSpendMax = maxAllSpend;
        _allModelsTokenMax = maxAllTokens;
        _allModelsRequestMax = maxAllRequests;

        if (_hoveredIndex is >= 0 && _hoveredIndex >= _slots.Count)
        {
            _hoveredIndex = null;
        }

        InvalidateVisual();
    }

    private void OnChartMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_slots.Count == 0 || _lastPlotRect.Width <= 0)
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

        var slotWidth = _lastPlotRect.Width / _slots.Count;
        var idx = (int)Math.Floor((pos.X - _lastPlotRect.Left) / slotWidth);
        idx = Math.Clamp(idx, 0, _slots.Count - 1);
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

        if (ActualWidth <= 20 || ActualHeight <= 20 || _slots.Count == 0)
        {
            return;
        }

        var scaleX = (float)(e.Info.Width / ActualWidth);
        var scaleY = (float)(e.Info.Height / ActualHeight);
        canvas.Save();
        canvas.Scale(scaleX, scaleY);

        var width = (float)ActualWidth;
        var height = (float)ActualHeight;

        var legendHeight = _metric == MetricKind.Spend ? 0f : 18f;
        const float leftPad = 38f;
        const float rightPad = 8f;
        const float topPad = 14f;
        var bottomPad = 20f + legendHeight;

        var plot = new SKRect(leftPad, topPad, Math.Max(leftPad + 10f, width - rightPad), Math.Max(topPad + 10f, height - bottomPad));
        _lastPlotRect = plot;

        var yMax = ComputeYMax();
        var axisTextColor = _isDarkTheme ? new SKColor(156, 163, 175) : new SKColor(100, 116, 139);
        var subtleGridColor = _isDarkTheme ? new SKColor(255, 255, 255, 14) : new SKColor(0, 0, 0, 14);

        using var axisFont = new SKFont(RegularTypeface, 10f) { Edging = SKFontEdging.Antialias };

        // 1. Billing period highlight rectangle
        DrawPeriodHighlight(canvas, plot);

        // 2. Subtle Y-axis labels & minimal ticks
        DrawYAxis(canvas, plot, yMax, axisFont, axisTextColor, subtleGridColor);

        // 3. Bars
        switch (_metric)
        {
            case MetricKind.Spend:
                DrawSpendBars(canvas, plot, yMax);
                DrawSafeSpendCurve(canvas, plot, yMax, RegularTypeface);
                break;

            case MetricKind.Tokens:
                DrawTokenBars(canvas, plot, yMax);
                DrawLegend(canvas, plot.Left, height - 12f, axisFont, axisTextColor,
                [
                    ("Prompt", BlueBar),
                    ("Completion", EmeraldBar),
                    ("Cache Read", AmberBar),
                    ("Cache Write", PurpleBar)
                ]);
                break;

            case MetricKind.Requests:
                DrawRequestBars(canvas, plot, yMax);
                DrawLegend(canvas, plot.Left, height - 12f, axisFont, axisTextColor,
                [
                    ("Success", GreenAccent),
                    ("Failed", RedBar)
                ]);
                break;
        }

        // 4. X-axis date labels
        DrawXAxis(canvas, plot, axisFont, axisTextColor);

        // 5. Interactive hover rule + floating value pill
        if (_hoveredIndex is { } hoverIdx && hoverIdx >= 0 && hoverIdx < _slots.Count)
        {
            DrawHoverOverlay(canvas, plot, hoverIdx, SemiBoldTypeface);
        }

        canvas.Restore();
    }

    private double ComputeYMax()
    {
        switch (_metric)
        {
            case MetricKind.Spend:
            {
                var safeMax = _safePoints.Count > 0 ? _safePoints.Max(p => p.Amount) : 0;
                var raw = Math.Max(Math.Max(_allModelsSpendMax, safeMax) * 1.08, 0.10);
                return NiceCeiling(raw);
            }
            case MetricKind.Tokens:
                return NiceCeiling(Math.Max(_allModelsTokenMax * 1.05, 10));
            case MetricKind.Requests:
            default:
                return NiceCeiling(Math.Max(_allModelsRequestMax * 1.05, 4));
        }
    }

    private void DrawPeriodHighlight(SKCanvas canvas, SKRect plot)
    {
        if (_periodStartLocalDay is null || _slots.Count == 0) return;

        var startIndex = -1;
        for (var i = 0; i < _slots.Count; i++)
        {
            if (_slots[i].LocalDay >= _periodStartLocalDay.Value)
            {
                startIndex = i;
                break;
            }
        }

        if (startIndex < 0) return;

        var slotWidth = plot.Width / _slots.Count;
        var left = plot.Left + startIndex * slotWidth;
        var rect = new SKRect(left, plot.Top, plot.Right, plot.Bottom);

        using var paint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            Color = _isDarkTheme ? new SKColor(59, 130, 246, 26) : new SKColor(59, 130, 246, 22),
            IsAntialias = true
        };
        canvas.DrawRect(rect, paint);
    }

    private void DrawYAxis(SKCanvas canvas, SKRect plot, double yMax, SKFont font, SKColor textColor, SKColor gridColor)
    {
        using var textPaint = new SKPaint { Color = textColor, IsAntialias = true };
        using var gridPaint = new SKPaint { Color = gridColor, StrokeWidth = 1f, IsAntialias = false };

        var steps = new[] { 0.0, 0.5, 1.0 };
        foreach (var frac in steps)
        {
            var val = yMax * frac;
            var y = plot.Bottom - (float)(frac * plot.Height);

            if (frac > 0)
            {
                canvas.DrawLine(plot.Left, y, plot.Right, y, gridPaint);
            }

            var label = FormatYAxisLabel(val, yMax);
            font.MeasureText(label, out var bounds);
            var labelX = Math.Max(2f, plot.Left - 8f - bounds.Width);
            var labelY = Math.Clamp(y - bounds.MidY, plot.Top + 6f, plot.Bottom);
            canvas.DrawText(label, labelX, labelY, SKTextAlign.Left, font, textPaint);
        }
    }

    private void DrawSpendBars(SKCanvas canvas, SKRect plot, double yMax)
    {
        var count = _slots.Count;
        var slotWidth = plot.Width / count;
        var barWidth = Math.Clamp(slotWidth * 0.70f, 3f, 16f);
        var minHeight = Math.Max(2.5f, plot.Height * 0.015f);

        for (var i = 0; i < count; i++)
        {
            var slot = _slots[i];
            if (slot.Spend <= 0) continue;

            var rawH = (float)(Math.Min(slot.Spend, yMax) / yMax) * plot.Height;
            var h = Math.Max(minHeight, rawH);
            var cx = plot.Left + (i + 0.5f) * slotWidth;
            var rect = new SKRect(cx - barWidth / 2f, plot.Bottom - h, cx + barWidth / 2f, plot.Bottom);

            double? safeLimit = _safeByDay.TryGetValue(slot.LocalDay, out var lim) ? lim : null;
            var severity = PacingStatusExtensions.ClassifySpendBar(slot.Spend, safeLimit);
            var color = severity switch
            {
                SpendBarSeverity.Overspend => RedBar,
                SpendBarSeverity.Warning => OrangeBar,
                _ => BlueBar
            };

            using var paint = new SKPaint { Style = SKPaintStyle.Fill, Color = color, IsAntialias = true };
            DrawTopRoundedBar(canvas, rect, 2f, paint);
        }
    }

    private void DrawSafeSpendCurve(SKCanvas canvas, SKRect plot, double yMax, SKTypeface typeface)
    {
        if (_safePoints.Count == 0 || _slots.Count == 0) return;

        var dayToIndex = new Dictionary<DateTime, int>(_slots.Count);
        for (var i = 0; i < _slots.Count; i++)
        {
            dayToIndex[_slots[i].LocalDay] = i;
        }

        var slotWidth = plot.Width / _slots.Count;
        var mapped = new List<SKPoint>();
        foreach (var (day, amount) in _safePoints.OrderBy(p => p.Day))
        {
            if (!dayToIndex.TryGetValue(day, out var idx)) continue;
            var x = plot.Left + (idx + 0.5f) * slotWidth;
            var clamped = Math.Clamp(amount, 0.0, yMax);
            var y = plot.Bottom - (float)(clamped / yMax) * plot.Height;
            mapped.Add(new SKPoint(x, y));
        }

        if (mapped.Count == 0) return;

        using var dashEffect = SKPathEffect.CreateDash([4f, 3f], 0f);
        using var linePaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.6f,
            Color = GreenAccent.WithAlpha(_isDarkTheme ? (byte)205 : (byte)220),
            PathEffect = dashEffect,
            IsAntialias = true
        };

        if (mapped.Count == 1)
        {
            var pt = mapped[0];
            canvas.DrawLine(Math.Max(plot.Left, pt.X - slotWidth * 0.45f), pt.Y, Math.Min(plot.Right, pt.X + slotWidth * 0.45f), pt.Y, linePaint);
        }
        else
        {
            using var path = new SKPath();
            path.MoveTo(mapped[0]);
            for (var i = 1; i < mapped.Count; i++)
            {
                path.LineTo(mapped[i]);
            }

            canvas.DrawPath(path, linePaint);
        }

        // Anchored "Optimum" label at final curve point
        var last = mapped[^1];
        using var optFont = new SKFont(typeface, 9.5f) { Edging = SKFontEdging.Antialias };
        using var optPaint = new SKPaint
        {
            Color = _isDarkTheme ? new SKColor(74, 222, 128, 225) : new SKColor(21, 128, 61, 235),
            IsAntialias = true
        };
        const string optLabel = "Optimum";
        optFont.MeasureText(optLabel, out var bounds);
        var labelX = Math.Clamp(last.X - bounds.Width + 2f, plot.Left + 2f, plot.Right - bounds.Width - 2f);
        var labelY = Math.Max(bounds.Height + 2f, last.Y - 4f);
        canvas.DrawText(optLabel, labelX, labelY, SKTextAlign.Left, optFont, optPaint);
    }

    private void DrawTokenBars(SKCanvas canvas, SKRect plot, double yMax)
    {
        var count = _slots.Count;
        var slotWidth = plot.Width / count;
        var barWidth = Math.Clamp(slotWidth * 0.70f, 3f, 16f);

        for (var i = 0; i < count; i++)
        {
            var slot = _slots[i];
            var segments = new (double Value, SKColor Color)[]
            {
                (slot.PromptTokens, BlueBar),
                (slot.CompletionTokens, EmeraldBar),
                (slot.CacheReadTokens, AmberBar),
                (slot.CacheWriteTokens, PurpleBar)
            };
            DrawStackedBar(canvas, plot, i, slotWidth, barWidth, yMax, segments);
        }
    }

    private void DrawRequestBars(SKCanvas canvas, SKRect plot, double yMax)
    {
        var count = _slots.Count;
        var slotWidth = plot.Width / count;
        var barWidth = Math.Clamp(slotWidth * 0.70f, 3f, 16f);

        for (var i = 0; i < count; i++)
        {
            var slot = _slots[i];
            var segments = new (double Value, SKColor Color)[]
            {
                (slot.SuccessfulRequests, GreenAccent),
                (slot.FailedRequests, RedBar)
            };
            DrawStackedBar(canvas, plot, i, slotWidth, barWidth, yMax, segments);
        }
    }

    private static void DrawStackedBar(
        SKCanvas canvas,
        SKRect plot,
        int index,
        float slotWidth,
        float barWidth,
        double yMax,
        (double Value, SKColor Color)[] segments)
    {
        var total = segments.Sum(s => s.Value);
        if (total <= 0) return;

        var cx = plot.Left + (index + 0.5f) * slotWidth;
        var left = cx - barWidth / 2f;
        var right = cx + barWidth / 2f;
        var currentBottom = plot.Bottom;

        var activeIndices = new List<int>();
        for (var s = 0; s < segments.Length; s++)
        {
            if (segments[s].Value > 0) activeIndices.Add(s);
        }

        for (var a = 0; a < activeIndices.Count; a++)
        {
            var seg = segments[activeIndices[a]];
            var h = (float)(Math.Min(seg.Value, yMax) / yMax) * plot.Height;
            h = Math.Max(1.5f, h);
            var top = Math.Max(plot.Top, currentBottom - h);
            var rect = new SKRect(left, top, right, currentBottom);

            using var paint = new SKPaint { Style = SKPaintStyle.Fill, Color = seg.Color, IsAntialias = true };
            if (a == activeIndices.Count - 1)
            {
                DrawTopRoundedBar(canvas, rect, 2f, paint);
            }
            else
            {
                canvas.DrawRect(rect, paint);
            }

            currentBottom = top;
        }
    }

    private void DrawXAxis(SKCanvas canvas, SKRect plot, SKFont font, SKColor textColor)
    {
        var count = _slots.Count;
        if (count == 0) return;

        using var textPaint = new SKPaint { Color = textColor, IsAntialias = true };
        var slotWidth = plot.Width / count;
        var step = Math.Max(1, (int)Math.Ceiling(count / 5.0));
        var labelY = plot.Bottom + 14f;

        var lastDrawnRight = float.NegativeInfinity;
        for (var i = 0; i < count; i += step)
        {
            DrawXTick(i);
        }

        // Always draw final tick if there's room
        if ((count - 1) % step != 0)
        {
            DrawXTick(count - 1);
        }

        void DrawXTick(int idx)
        {
            var label = _slots[idx].LocalDay.ToString("d. MMM", CultureInfo.InvariantCulture);
            font.MeasureText(label, out var bounds);
            var cx = plot.Left + (idx + 0.5f) * slotWidth;
            var x = Math.Clamp(cx - bounds.Width / 2f, plot.Left, plot.Right - bounds.Width);
            if (x < lastDrawnRight + 10f) return;

            canvas.DrawText(label, x, labelY, SKTextAlign.Left, font, textPaint);
            lastDrawnRight = x + bounds.Width;
        }
    }

    private static void DrawLegend(
        SKCanvas canvas,
        float startX,
        float baselineY,
        SKFont font,
        SKColor textColor,
        (string Label, SKColor Color)[] items)
    {
        using var textPaint = new SKPaint { Color = textColor, IsAntialias = true };
        var x = startX;

        foreach (var (label, color) in items)
        {
            using var dotPaint = new SKPaint { Style = SKPaintStyle.Fill, Color = color, IsAntialias = true };
            canvas.DrawCircle(x + 3.5f, baselineY - 3.5f, 3.5f, dotPaint);
            x += 11f;

            font.MeasureText(label, out var bounds);
            canvas.DrawText(label, x, baselineY, SKTextAlign.Left, font, textPaint);
            x += bounds.Width + 12f;
        }
    }

    private void DrawHoverOverlay(SKCanvas canvas, SKRect plot, int hoverIdx, SKTypeface boldTypeface)
    {
        var slot = _slots[hoverIdx];
        var slotWidth = plot.Width / _slots.Count;
        var cx = plot.Left + (hoverIdx + 0.5f) * slotWidth;

        // Vertical hover guide line
        using (var rulePaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1f,
            Color = _isDarkTheme ? new SKColor(255, 255, 255, 90) : new SKColor(0, 0, 0, 80),
            IsAntialias = false
        })
        {
            canvas.DrawLine(cx, plot.Top, cx, plot.Bottom, rulePaint);
        }

        // Hover pill label
        var dateText = slot.LocalDay.ToString("d. MMM", CultureInfo.InvariantCulture);
        var valueText = _metric switch
        {
            MetricKind.Spend => $"${slot.Spend.ToString("F2", CultureInfo.InvariantCulture)}",
            MetricKind.Tokens => FormatCompact(slot.TotalTokens) + " tok",
            MetricKind.Requests => slot.FailedRequests > 0
                ? $"{slot.TotalRequests.ToString(CultureInfo.InvariantCulture)} req ({slot.FailedRequests.ToString(CultureInfo.InvariantCulture)} fail)"
                : $"{slot.TotalRequests.ToString(CultureInfo.InvariantCulture)} req",
            _ => ""
        };
        var pillText = $"{dateText}  {valueText}";

        using var pillFont = new SKFont(boldTypeface, 10.5f) { Edging = SKFontEdging.Antialias };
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

    private static void DrawTopRoundedBar(SKCanvas canvas, SKRect rect, float radius, SKPaint paint)
    {
        var r = Math.Min(radius, Math.Min(rect.Width / 2f, rect.Height / 2f));
        using var rrect = new SKRoundRect();
        rrect.SetRectRadii(rect, [new SKPoint(r, r), new SKPoint(r, r), SKPoint.Empty, SKPoint.Empty]);
        canvas.DrawRoundRect(rrect, paint);
    }

    private string FormatYAxisLabel(double val, double max) => _metric switch
    {
        MetricKind.Spend => max < 2.0
            ? $"${val.ToString("F2", CultureInfo.InvariantCulture)}"
            : $"${Math.Round(val).ToString("F0", CultureInfo.InvariantCulture)}",
        _ => FormatCompact(val)
    };

    private static string FormatCompact(double value) => value switch
    {
        >= 1_000_000 => $"{(value / 1_000_000.0).ToString("F1", CultureInfo.InvariantCulture)}M",
        >= 1_000 => $"{(value / 1_000.0).ToString("F0", CultureInfo.InvariantCulture)}K",
        _ => Math.Round(value).ToString("F0", CultureInfo.InvariantCulture)
    };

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

    private static DateTime ParseLocalDay(string dateKey)
    {
        if (DateTime.TryParseExact(dateKey, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc))
        {
            return new DateTime(utc.Year, utc.Month, utc.Day, 0, 0, 0, DateTimeKind.Local);
        }

        return DateTime.Today;
    }

    private sealed record DaySlot(
        string DateKey,
        DateTime LocalDay,
        double Spend,
        int PromptTokens,
        int CompletionTokens,
        int CacheReadTokens,
        int CacheWriteTokens,
        int SuccessfulRequests,
        int FailedRequests)
    {
        public int TotalTokens => PromptTokens + CompletionTokens + CacheReadTokens + CacheWriteTokens;
        public int TotalRequests => SuccessfulRequests + FailedRequests;
    }
}
