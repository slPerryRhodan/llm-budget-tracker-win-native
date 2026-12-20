using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;
using Forms = System.Windows.Forms;

namespace LLMBudgetTracker.App.Services;

/// <summary>
/// Persists Dashboard & Floating Widget window bounds and validates them against active
/// Windows monitor work areas, plus enables Windows 11 DWM rounded corners.
/// </summary>
public static class WindowBoundsPersistence
{
    public const double DefaultDashboardWidth = 760;
    public const double DefaultDashboardHeight = 600;
    public const double MinDashboardWidth = 580;
    public const double MinDashboardHeight = 440;

    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    public static void ApplyWindows11RoundedCorners(Window window)
    {
        window.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            var preference = DwmwcpRound;
            _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref preference, sizeof(int));
        };
    }

    public static void ConfigureDashboardWindow(Window window, ISettingsStore settings)
    {
        window.MinWidth = MinDashboardWidth;
        window.MinHeight = MinDashboardHeight;
        window.Width = DefaultDashboardWidth;
        window.Height = DefaultDashboardHeight;

        var raw = settings.GetString(StorageKeys.Dashboard.FrameKey);
        if (TryParseBounds(raw, out var left, out var top, out var width, out var height) &&
            IsVisibleOnAnyScreen(left, top, width, height))
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = left;
            window.Top = top;
            window.Width = Math.Max(MinDashboardWidth, width);
            window.Height = Math.Max(MinDashboardHeight, height);
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        void SaveBounds()
        {
            if (window.WindowState != WindowState.Normal) return;
            var value = string.Join(",",
                window.Left.ToString("F0", CultureInfo.InvariantCulture),
                window.Top.ToString("F0", CultureInfo.InvariantCulture),
                window.Width.ToString("F0", CultureInfo.InvariantCulture),
                window.Height.ToString("F0", CultureInfo.InvariantCulture));
            settings.SetString(StorageKeys.Dashboard.FrameKey, value);
        }

        window.LocationChanged += (_, _) => SaveBounds();
        window.SizeChanged += (_, _) => SaveBounds();
    }

    /// <summary>
    /// Positions a flyout popover near the Windows taskbar notification area on the active screen.
    /// </summary>
    public static void PositionNearTaskbar(Window popover)
    {
        var cursor = Forms.Control.MousePosition;
        var screen = Forms.Screen.FromPoint(cursor);
        var dpiScale = GetDpiScale(popover);

        var workLeft = screen.WorkingArea.Left / dpiScale.X;
        var workTop = screen.WorkingArea.Top / dpiScale.Y;
        var workRight = screen.WorkingArea.Right / dpiScale.X;
        var workBottom = screen.WorkingArea.Bottom / dpiScale.Y;
        var cursorX = cursor.X / dpiScale.X;

        const double margin = 12;
        var width = popover.ActualWidth > 0 ? popover.ActualWidth : popover.Width;
        var height = popover.ActualHeight > 0 ? popover.ActualHeight : popover.MaxHeight;

        // Center horizontally near cursor, clamped within monitor work area
        var left = Math.Clamp(cursorX - width / 2.0, workLeft + margin, Math.Max(workLeft + margin, workRight - width - margin));
        // Anchor above bottom taskbar (or below top taskbar if taskbar is on top)
        var screenTop = screen.Bounds.Top / dpiScale.Y;
        var isTaskbarTop = workTop > screenTop + 10;
        var top = isTaskbarTop
            ? workTop + margin
            : Math.Max(workTop + margin, workBottom - height - margin);

        popover.Left = left;
        popover.Top = top;
    }

    public static void RestoreFloatingWidgetPosition(Window widget, ISettingsStore settings)
    {
        var savedLeft = settings.GetDouble(StorageKeys.App.FloatingWidgetLeft);
        var savedTop = settings.GetDouble(StorageKeys.App.FloatingWidgetTop);
        if (savedLeft is not null && savedTop is not null &&
            IsVisibleOnAnyScreen(savedLeft.Value, savedTop.Value, widget.Width, widget.Height))
        {
            widget.Left = savedLeft.Value;
            widget.Top = savedTop.Value;
            return;
        }

        var work = SystemParameters.WorkArea;
        widget.Left = work.Right - widget.Width - 16;
        widget.Top = work.Bottom - widget.Height - 16;
    }

    public static void SaveFloatingWidgetPosition(Window widget, ISettingsStore settings)
    {
        settings.SetDouble(StorageKeys.App.FloatingWidgetLeft, widget.Left);
        settings.SetDouble(StorageKeys.App.FloatingWidgetTop, widget.Top);
    }

    private static bool TryParseBounds(string? raw, out double left, out double top, out double width, out double height)
    {
        left = top = width = height = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var parts = raw.Split(',');
        if (parts.Length != 4) return false;
        return double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out left) &&
               double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out top) &&
               double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out width) &&
               double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out height) &&
               width > 100 && height > 100;
    }

    private static bool IsVisibleOnAnyScreen(double left, double top, double width, double height)
    {
        var rect = new System.Drawing.Rectangle((int)left, (int)top, (int)Math.Max(width, 50), (int)Math.Max(height, 50));
        return Forms.Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(rect));
    }

    private static (double X, double Y) GetDpiScale(Visual visual)
    {
        var source = PresentationSource.FromVisual(visual);
        if (source?.CompositionTarget is not null)
        {
            return (source.CompositionTarget.TransformToDevice.M11, source.CompositionTarget.TransformToDevice.M22);
        }

        return (1.0, 1.0);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int pvAttribute, int cbAttribute);
}
