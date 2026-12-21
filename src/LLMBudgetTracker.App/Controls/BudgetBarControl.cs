using LLMBudgetTracker.Core.Models;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using SkiaSharp.Views.WPF;

namespace LLMBudgetTracker.App.Controls;

/// <summary>
/// Multi-marker pacing progress bar mirroring the macOS BudgetBar:
/// solid spent fill, translucent projection extension, dashed Optimum pace line,
/// blue projected-total line, and Max budget cap marker.
/// </summary>
public sealed class BudgetBarControl : SKElement
{
    private PacingBarValues? _values;
    private SKColor _statusColor = new(34, 197, 94);
    private bool _isDarkTheme = true;

    public BudgetBarControl()
    {
        Height = 28;
        SizeChanged += (_, _) => InvalidateVisual();
    }

    public void Update(PacingInfo? pacing, string statusHexColor, bool isDarkTheme)
    {
        _values = pacing is null
            ? null
            : new PacingBarValues(pacing.Spend, pacing.MaxBudget, pacing.ExpectedUse, pacing.PredictedTotal);
        _statusColor = SKColor.TryParse(statusHexColor, out var c) ? c : new SKColor(34, 197, 94);
        _isDarkTheme = isDarkTheme;
        InvalidateVisual();
    }

    public void Update(AntigravityPacing? pacing, string statusHexColor, bool isDarkTheme)
    {
        _values = pacing?.ToBarValues();
        _statusColor = SKColor.TryParse(statusHexColor, out var c) ? c : new SKColor(34, 197, 94);
        _isDarkTheme = isDarkTheme;
        InvalidateVisual();
    }

    protected override void OnPaintSurface(SKPaintSurfaceEventArgs e)
    {
        base.OnPaintSurface(e);
        var canvas = e.Surface.Canvas;
        canvas.Clear(SKColors.Transparent);

        if (_values is null || ActualWidth <= 4 || ActualHeight <= 4)
        {
            return;
        }

        var scaleX = (float)(e.Info.Width / ActualWidth);
        var scaleY = (float)(e.Info.Height / ActualHeight);
        canvas.Save();
        canvas.Scale(scaleX, scaleY);

        var width = (float)ActualWidth;
        var height = (float)ActualHeight;
        const float barHeight = 14f;
        const float capWidth = 3f;
        const float cornerRadius = 7f;
        var barY = (height - barHeight) / 2f;
        var usableWidth = Math.Max(width - capWidth, 0f);
        var scaleMax = Math.Max(_values.Max, _values.Projected);

        float XPos(double value)
        {
            if (scaleMax <= 0) return 0f;
            var clamped = Math.Clamp(value, 0.0, scaleMax);
            return (float)(clamped / scaleMax) * usableWidth;
        }

        // 1. Background track
        var trackRect = new SKRect(0, barY, usableWidth, barY + barHeight);
        using (var trackPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            Color = _isDarkTheme ? new SKColor(255, 255, 255, 34) : new SKColor(0, 0, 0, 26),
            IsAntialias = true
        })
        {
            canvas.DrawRoundRect(trackRect, cornerRadius, cornerRadius, trackPaint);
        }

        // 2. Translucent projection extension (from used to projected total)
        var projStart = XPos(_values.Used);
        var projEnd = XPos(_values.Projected);
        if (projEnd > projStart)
        {
            var projRect = new SKRect(
                Math.Max(0, projStart - cornerRadius),
                barY,
                Math.Min(usableWidth, projEnd),
                barY + barHeight);
            using var projPaint = new SKPaint
            {
                Style = SKPaintStyle.Fill,
                Color = _statusColor.WithAlpha(_isDarkTheme ? (byte)62 : (byte)55),
                IsAntialias = true
            };
            canvas.DrawRoundRect(projRect, cornerRadius, cornerRadius, projPaint);
        }

        // 3. Solid used bar
        var spendWidth = _values.Used > 0.01 ? Math.Min(usableWidth, Math.Max(6f, XPos(_values.Used))) : 0f;
        if (spendWidth > 0.5f)
        {
            var spendRect = new SKRect(0, barY, spendWidth, barY + barHeight);
            using var spendPaint = new SKPaint
            {
                Style = SKPaintStyle.Fill,
                Color = _statusColor,
                IsAntialias = true
            };
            canvas.DrawRoundRect(spendRect, cornerRadius, cornerRadius, spendPaint);
        }

        // 4. Dashed vertical Optimum pace marker (expected use by now)
        if (_values.Expected > 0.01)
        {
            var paceX = XPos(_values.Expected);
            using var dashEffect = SKPathEffect.CreateDash([3f, 3f], 0f);
            using var pacePaint = new SKPaint
            {
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.5f,
                Color = _isDarkTheme ? new SKColor(255, 255, 255, 195) : new SKColor(24, 24, 27, 185),
                PathEffect = dashEffect,
                IsAntialias = true
            };
            canvas.DrawLine(paceX, barY - 5f, paceX, barY + barHeight + 5f, pacePaint);
        }

        // 5. Blue vertical Projected finish marker
        if (_values.Projected > 0.01)
        {
            var projectionX = Math.Clamp(XPos(_values.Projected), 1f, width - 1f);
            using var projLinePaint = new SKPaint
            {
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 2f,
                Color = new SKColor(59, 130, 246, 225),
                IsAntialias = true
            };
            canvas.DrawLine(projectionX, barY - 4f, projectionX, barY + barHeight + 4f, projLinePaint);
        }

        // 6. Max budget cap vertical tick
        var capX = Math.Clamp(XPos(_values.Max), 0f, width - capWidth);
        var capRect = new SKRect(capX, barY - 4f, capX + capWidth, barY + barHeight + 4f);
        using (var capPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            Color = _isDarkTheme ? new SKColor(255, 255, 255, 185) : new SKColor(24, 24, 27, 180),
            IsAntialias = true
        })
        {
            canvas.DrawRoundRect(capRect, 1.5f, 1.5f, capPaint);
        }

        canvas.Restore();
    }
}
