using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using LLMBudgetTracker.Core.Models;
using Microsoft.Win32;
using SkiaSharp;

namespace LLMBudgetTracker.App.Services;

/// <summary>
/// Renders crisp DPI-aware square Windows System Tray icons using SkiaSharp
/// matching the configured indicator style (Bar, Line, Ring, Dot, ColoredText, TextOnly)
/// with automatic Windows Light/Dark taskbar awareness.
/// </summary>
public static class TrayIconRenderer
{
    private const int SmCxSmIcon = 49;
    private static readonly SKColor ErrorRed = new(239, 68, 68);
    private static readonly SKTypeface BoldSegoeTypeface = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold);

    public static int GetTaskbarIconPixelSize()
    {
        var smIcon = GetSystemMetrics(SmCxSmIcon);
        return Math.Clamp(smIcon > 0 ? smIcon : 32, 16, 64);
    }

    public static Icon CreateTrayIcon(
        MenuBarIconStyle style,
        MenuBarLinePosition linePosition,
        TrayDisplayState state,
        int? pixelSize = null,
        string? badgeText = null)
    {
        var size = Math.Clamp(pixelSize ?? GetTaskbarIconPixelSize(), 16, 64);
        var clamped = (float)Math.Clamp(state.Progress, 0.0, 1.0);
        var isLightTaskbar = IsTaskbarLightTheme();

        var accent = state.IsError
            ? ErrorRed
            : ParseHex(state.PacingStatus.HexColor());
        var barFillAccent = state.IsError
            ? ErrorRed
            : BarFillColor(state.PacingStatus, accent);
        var readableAccent = state.IsError
            ? ErrorRed
            : ReadableTextAccent(state.PacingStatus, accent, isLightTaskbar);
        var trackColor = isLightTaskbar
            ? new SKColor(0, 0, 0, 58)
            : new SKColor(255, 255, 255, 72);
        var textColor = state.IsError
            ? ErrorRed
            : isLightTaskbar
                ? new SKColor(20, 20, 20)
                : SKColors.White;

        var info = new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);

        switch (style)
        {
            case MenuBarIconStyle.Bar:
                DrawBar(canvas, size, clamped, state, barFillAccent, isLightTaskbar);
                break;

            case MenuBarIconStyle.Line:
                DrawLine(canvas, size, clamped, state, linePosition, accent, trackColor, textColor);
                break;

            case MenuBarIconStyle.Ring:
                DrawRing(canvas, size, clamped, state, accent, trackColor, textColor);
                break;

            case MenuBarIconStyle.Dot:
                DrawDot(canvas, size, state, accent, textColor, isLightTaskbar);
                break;

            case MenuBarIconStyle.ColoredText:
                DrawCenteredText(canvas, state.CompactText, new SKRect(1f, 1f, size - 1f, size - 1f), readableAccent, shadow: false, heightRatio: 0.72f);
                break;

            case MenuBarIconStyle.TextOnly:
            default:
                DrawCenteredText(canvas, state.CompactText, new SKRect(1f, 1f, size - 1f, size - 1f), textColor, shadow: false, heightRatio: 0.72f);
                break;
        }

        if (!string.IsNullOrWhiteSpace(badgeText))
        {
            DrawCornerBadge(canvas, size, badgeText.Trim(), isLightTaskbar);
        }

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var ms = new MemoryStream(data.ToArray());
        using var bitmap = new Bitmap(ms);
        var hIcon = bitmap.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(hIcon).Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    public static bool IsTaskbarLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                writable: false);
            var val = key?.GetValue("SystemUsesLightTheme");
            return val is int intVal && intVal == 1;
        }
        catch
        {
            return false;
        }
    }

    private static void DrawBar(
        SKCanvas canvas,
        int size,
        float progress,
        TrayDisplayState state,
        SKColor fillAccent,
        bool isLightTaskbar)
    {
        var pad = 0.5f;
        var rect = new SKRect(pad, pad, size - pad, size - pad);
        var radius = Math.Max(2.5f, size * 0.19f);
        using var roundRect = new SKRoundRect(rect, radius, radius);

        // Dark translucent pill background guarantees high-contrast white text across both
        // filled and unfilled segments on light and dark Windows taskbars.
        using (var bgPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            Color = isLightTaskbar ? new SKColor(30, 32, 36, 232) : new SKColor(30, 32, 36, 215),
            IsAntialias = true
        })
        {
            canvas.DrawRoundRect(roundRect, bgPaint);
        }

        canvas.Save();
        canvas.ClipRoundRect(roundRect, SKClipOperation.Intersect, antialias: true);

        if (state.IsError)
        {
            using var errBg = new SKPaint
            {
                Style = SKPaintStyle.Fill,
                Color = ErrorRed.WithAlpha(75),
                IsAntialias = true
            };
            canvas.DrawRect(rect, errBg);
        }
        else if (state.HasProgress && progress > 0.001f)
        {
            var fillWidth = Math.Max(1.5f, rect.Width * progress);
            var fillRect = new SKRect(rect.Left, rect.Top, rect.Left + fillWidth, rect.Bottom);
            using var fillPaint = new SKPaint
            {
                Style = SKPaintStyle.Fill,
                Color = fillAccent.WithAlpha(215),
                IsAntialias = true
            };
            canvas.DrawRect(fillRect, fillPaint);
        }

        canvas.Restore();

        // Crisp subtle border
        using (var borderPaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(1f, size * 0.045f),
            Color = state.IsError
                ? ErrorRed.WithAlpha(220)
                : isLightTaskbar
                    ? new SKColor(0, 0, 0, 100)
                    : new SKColor(255, 255, 255, 85),
            IsAntialias = true
        })
        {
            canvas.DrawRoundRect(roundRect, borderPaint);
        }

        var insetX = Math.Max(1.25f, size * 0.07f);
        var insetY = Math.Max(1.25f, size * 0.08f);
        var textBounds = new SKRect(rect.Left + insetX, rect.Top + insetY, rect.Right - insetX, rect.Bottom - insetY);
        var labelColor = state.IsError ? new SKColor(254, 202, 202) : SKColors.White;
        DrawCenteredText(canvas, state.CompactText, textBounds, labelColor, shadow: true, heightRatio: 0.72f);
    }

    private static void DrawLine(
        SKCanvas canvas,
        int size,
        float progress,
        TrayDisplayState state,
        MenuBarLinePosition linePosition,
        SKColor accent,
        SKColor trackColor,
        SKColor textColor)
    {
        var padX = Math.Max(1f, size * 0.05f);
        var padY = Math.Max(1f, size * 0.06f);
        var barHeight = Math.Max(2.5f, MathF.Round(size * 0.20f));
        var barRadius = barHeight / 2f;

        var barTop = linePosition == MenuBarLinePosition.Above
            ? padY
            : size - padY - barHeight;
        var barRect = new SKRect(padX, barTop, size - padX, barTop + barHeight);

        using (var trackPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            Color = state.IsError ? ErrorRed.WithAlpha(115) : trackColor,
            IsAntialias = true
        })
        {
            canvas.DrawRoundRect(barRect, barRadius, barRadius, trackPaint);
        }

        if (!state.IsError && state.HasProgress && progress > 0.001f)
        {
            var fillWidth = Math.Max(barHeight, barRect.Width * progress);
            var fillRect = new SKRect(barRect.Left, barRect.Top, Math.Min(barRect.Right, barRect.Left + fillWidth), barRect.Bottom);
            using var fillPaint = new SKPaint
            {
                Style = SKPaintStyle.Fill,
                Color = accent,
                IsAntialias = true
            };
            canvas.DrawRoundRect(fillRect, barRadius, barRadius, fillPaint);
        }

        var gap = Math.Max(1f, size * 0.05f);
        var textRect = linePosition == MenuBarLinePosition.Above
            ? new SKRect(1f, barRect.Bottom + gap, size - 1f, size - 0.5f)
            : new SKRect(1f, 0.5f, size - 1f, barRect.Top - gap);

        DrawCenteredText(canvas, state.CompactText, textRect, textColor, shadow: false, heightRatio: 0.86f);
    }

    private static void DrawRing(
        SKCanvas canvas,
        int size,
        float progress,
        TrayDisplayState state,
        SKColor accent,
        SKColor trackColor,
        SKColor textColor)
    {
        var stroke = Math.Max(2f, size * 0.11f);
        var pad = stroke / 2f + 0.75f;
        var rect = new SKRect(pad, pad, size - pad, size - pad);

        using (var trackPaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = stroke,
            Color = state.IsError ? ErrorRed.WithAlpha(185) : trackColor,
            IsAntialias = true
        })
        {
            canvas.DrawOval(rect, trackPaint);
        }

        if (!state.IsError && state.HasProgress && progress > 0.001f)
        {
            using var arcPaint = new SKPaint
            {
                Style = SKPaintStyle.Stroke,
                StrokeWidth = stroke,
                StrokeCap = SKStrokeCap.Round,
                Color = accent,
                IsAntialias = true
            };
            using var path = new SKPath();
            path.AddArc(rect, -90f, 360f * progress);
            canvas.DrawPath(path, arcPaint);
        }

        var innerPad = pad + stroke * 0.85f;
        var textRect = new SKRect(innerPad, innerPad, size - innerPad, size - innerPad);
        DrawCenteredText(canvas, state.CompactText, textRect, textColor, shadow: false, heightRatio: 0.78f);
    }

    private static void DrawDot(
        SKCanvas canvas,
        int size,
        TrayDisplayState state,
        SKColor accent,
        SKColor textColor,
        bool isLightTaskbar)
    {
        var dotRadius = Math.Max(2f, size * 0.135f);
        var cx = size / 2f;
        var cy = Math.Max(1f, size * 0.05f) + dotRadius;

        using (var fill = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            Color = accent,
            IsAntialias = true
        })
        {
            canvas.DrawCircle(cx, cy, dotRadius, fill);
        }

        using (var border = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(0.75f, size * 0.035f),
            Color = isLightTaskbar ? new SKColor(0, 0, 0, 75) : new SKColor(255, 255, 255, 95),
            IsAntialias = true
        })
        {
            canvas.DrawCircle(cx, cy, dotRadius, border);
        }

        var textTop = cy + dotRadius + Math.Max(1f, size * 0.04f);
        var textRect = new SKRect(1f, textTop, size - 1f, size - 0.5f);
        DrawCenteredText(canvas, state.CompactText, textRect, textColor, shadow: false, heightRatio: 0.88f);
    }

    private static void DrawCornerBadge(SKCanvas canvas, int size, string badgeText, bool isLightTaskbar)
    {
        var label = badgeText.Length <= 2 ? badgeText : badgeText[..2];
        var badgeHeight = Math.Max(7.5f, size * 0.38f);
        var badgeWidth = label.Length == 1
            ? badgeHeight
            : Math.Min(size * 0.62f, badgeHeight * 1.48f);

        var rect = new SKRect(
            size - badgeWidth - 0.5f,
            size - badgeHeight - 0.5f,
            size - 0.5f,
            size - 0.5f);
        var radius = badgeHeight * 0.38f;
        using var rr = new SKRoundRect(rect, radius, radius);

        var bgColor = label == "$"
            ? new SKColor(37, 99, 235, 242)   // Blue badge for LiteLLM
            : new SKColor(124, 58, 237, 242); // Violet badge for Antigravity/Gemini

        using (var bg = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            Color = bgColor,
            IsAntialias = true
        })
        {
            canvas.DrawRoundRect(rr, bg);
        }

        using (var border = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(0.6f, size * 0.03f),
            Color = isLightTaskbar ? new SKColor(255, 255, 255, 220) : new SKColor(15, 23, 42, 235),
            IsAntialias = true
        })
        {
            canvas.DrawRoundRect(rr, border);
        }

        var inset = Math.Max(0.75f, size * 0.035f);
        var textRect = new SKRect(rect.Left + inset, rect.Top + inset * 0.5f, rect.Right - inset, rect.Bottom - inset * 0.5f);
        DrawCenteredText(canvas, label, textRect, SKColors.White, shadow: false, heightRatio: 0.85f);
    }

    private static void DrawCenteredText(
        SKCanvas canvas,
        string text,
        SKRect targetRect,
        SKColor color,
        bool shadow,
        float heightRatio)
    {
        if (string.IsNullOrEmpty(text)) return;

        var maxWidth = Math.Max(4f, targetRect.Width);
        var maxHeight = Math.Max(4f, targetRect.Height * heightRatio);

        using var font = CreateFittedFont(BoldSegoeTypeface, text, maxWidth, maxHeight);
        font.MeasureText(text, out var bounds);

        var x = targetRect.MidX - bounds.MidX;
        var y = targetRect.MidY - bounds.MidY;

        if (shadow)
        {
            using var shadowPaint = new SKPaint
            {
                Color = new SKColor(0, 0, 0, 165),
                IsAntialias = true
            };
            canvas.DrawText(text, x + 0.5f, y + 0.75f, SKTextAlign.Left, font, shadowPaint);
        }

        using var textPaint = new SKPaint
        {
            Color = color,
            IsAntialias = true
        };
        canvas.DrawText(text, x, y, SKTextAlign.Left, font, textPaint);
    }

    private static SKFont CreateFittedFont(SKTypeface typeface, string text, float maxWidth, float maxHeight)
    {
        var font = new SKFont(typeface, Math.Max(6f, maxHeight * 1.25f))
        {
            Edging = SKFontEdging.Antialias,
            Hinting = SKFontHinting.Normal
        };

        for (var i = 0; i < 2; i++)
        {
            font.MeasureText(text, out var bounds);
            if (bounds.Width <= 0 || bounds.Height <= 0) break;

            var scaleX = maxWidth / bounds.Width;
            var scaleY = maxHeight / bounds.Height;
            var scale = Math.Min(scaleX, scaleY);
            if (scale >= 0.98f && scale <= 1.02f) break;
            if (i == 0 || scale < 1.0f)
            {
                font.Size = Math.Max(5.5f, font.Size * Math.Min(scale, 1.0f));
            }
        }

        return font;
    }

    private static SKColor BarFillColor(PacingStatus status, SKColor fallback) => status switch
    {
        // Slightly deeper amber for white-text contrast over yellow progress fill
        PacingStatus.OnTrack => new SKColor(202, 138, 4),
        _ => fallback
    };

    private static SKColor ReadableTextAccent(PacingStatus status, SKColor fallback, bool isLightTaskbar)
    {
        if (!isLightTaskbar) return fallback;
        return status switch
        {
            PacingStatus.UnderPace => new SKColor(21, 128, 61),
            PacingStatus.OnTrack => new SKColor(180, 83, 9),
            PacingStatus.NearLimit => new SKColor(194, 65, 12),
            PacingStatus.OverPace => new SKColor(220, 38, 38),
            _ => new SKColor(75, 85, 99)
        };
    }

    private static SKColor ParseHex(string hex) =>
        SKColor.TryParse(hex, out var c) ? c : new SKColor(107, 114, 128);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
