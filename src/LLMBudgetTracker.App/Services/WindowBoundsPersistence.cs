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

    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaSystemBackdropType = 38;
    private const int DwmwcpRound = 2;
    private const int DwmsbtTransientWindow = 3; // Frosted Acrylic
    private const uint DwmwaColorNone = 0xFFFFFFFE;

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

    /// <summary>
    /// Enables native Windows 11 GPU-composited Frosted Acrylic backdrop, rounded corners,
    /// and hides the default DWM border so a custom specular glass rim renders cleanly.
    /// Returns true if native Windows 11 Acrylic is supported and applied.
    /// </summary>
    public static bool ApplyWindows11AcrylicBackdrop(Window window, bool isDark)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return false;

        if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
        {
            target.BackgroundColor = Colors.Transparent;
        }

        UpdateWindows11DarkMode(window, isDark);

        var corner = DwmwcpRound;
        _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));

        var borderNone = DwmwaColorNone;
        _ = DwmSetWindowAttributeUInt(hwnd, DwmwaBorderColor, ref borderNone, sizeof(uint));

        if (Environment.OSVersion.Version.Build >= 22621)
        {
            var backdrop = DwmsbtTransientWindow;
            var hr = DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref backdrop, sizeof(int));
            return hr == 0;
        }

        return false;
    }

    public static void UpdateWindows11DarkMode(Window window, bool isDark)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        var dark = isDark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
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

    /// <summary>
    /// Positions a flyout popover anchored directly above (or below, for a top taskbar)
    /// the given screen DIP rectangle (such as the docked or floating widget).
    /// </summary>
    public static void PositionNearRect(Window popover, Rect anchorDip)
    {
        var dpiScale = GetDpiScale(popover);
        var centerPx = new System.Drawing.Point(
            (int)((anchorDip.Left + anchorDip.Width / 2.0) * dpiScale.X),
            (int)((anchorDip.Top + anchorDip.Height / 2.0) * dpiScale.Y));
        var screen = Forms.Screen.FromPoint(centerPx);

        var workLeft = screen.WorkingArea.Left / dpiScale.X;
        var workTop = screen.WorkingArea.Top / dpiScale.Y;
        var workRight = screen.WorkingArea.Right / dpiScale.X;
        var workBottom = screen.WorkingArea.Bottom / dpiScale.Y;
        var screenTop = screen.Bounds.Top / dpiScale.Y;

        const double margin = 10;
        var width = popover.ActualWidth > 0 ? popover.ActualWidth : popover.Width;
        var height = popover.ActualHeight > 0 ? popover.ActualHeight : popover.MaxHeight;

        var anchorCenterX = anchorDip.Left + anchorDip.Width / 2.0;
        var left = Math.Clamp(
            anchorCenterX - width / 2.0,
            workLeft + margin,
            Math.Max(workLeft + margin, workRight - width - margin));

        var isTaskbarTop = workTop > screenTop + 10;
        double top;
        if (isTaskbarTop && anchorDip.Top <= workTop + 8)
        {
            top = Math.Max(workTop + margin, anchorDip.Bottom + margin);
        }
        else if (anchorDip.Top >= workBottom - 8)
        {
            // Anchored on bottom taskbar
            top = Math.Max(workTop + margin, workBottom - height - margin);
        }
        else
        {
            // Floating anchor: prefer opening above if enough room, otherwise below
            var aboveTop = anchorDip.Top - height - margin;
            top = aboveTop >= workTop + margin
                ? aboveTop
                : Math.Min(Math.Max(workTop + margin, anchorDip.Bottom + margin), Math.Max(workTop + margin, workBottom - height - margin));
        }

        popover.Left = left;
        popover.Top = top;
    }

    public const double DefaultFloatingWidgetWidth = 118;
    public const double MinFloatingWidgetWidth = 72;
    public const double MaxFloatingWidgetWidth = 420;
    public const double DefaultFloatingWidgetHeight = 24;
    public const double MinFloatingWidgetHeight = 18;
    public const double MaxFloatingWidgetHeight = 180;
    public const double MinDockedWidgetWidth = 76;
    public const double MaxDockedWidgetWidth = 680;

    public static void RestoreFloatingWidgetPosition(Window widget, ISettingsStore settings)
    {
        var savedWidth = settings.GetDouble(StorageKeys.App.FloatingWidgetWidth);
        widget.Width = savedWidth is not null
            ? Math.Clamp(savedWidth.Value, MinFloatingWidgetWidth, MaxFloatingWidgetWidth)
            : DefaultFloatingWidgetWidth;

        var savedHeight = settings.GetDouble(StorageKeys.App.FloatingWidgetHeight);
        widget.Height = savedHeight is not null
            ? Math.Clamp(savedHeight.Value, MinFloatingWidgetHeight, MaxFloatingWidgetHeight)
            : DefaultFloatingWidgetHeight;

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

    public static void SnapFloatingWidgetToScreenEdges(Window widget, double snapThreshold = 14, double edgeMargin = 6)
    {
        var dpiScale = GetDpiScale(widget);
        var centerPx = new System.Drawing.Point(
            (int)((widget.Left + widget.Width / 2.0) * dpiScale.X),
            (int)((widget.Top + widget.Height / 2.0) * dpiScale.Y));
        var screen = Forms.Screen.FromPoint(centerPx);

        var workLeft = screen.WorkingArea.Left / dpiScale.X;
        var workTop = screen.WorkingArea.Top / dpiScale.Y;
        var workRight = screen.WorkingArea.Right / dpiScale.X;
        var workBottom = screen.WorkingArea.Bottom / dpiScale.Y;

        var left = widget.Left;
        var top = widget.Top;
        var width = widget.ActualWidth > 0 ? widget.ActualWidth : widget.Width;
        var height = widget.ActualHeight > 0 ? widget.ActualHeight : widget.Height;

        if (Math.Abs(left - (workLeft + edgeMargin)) <= snapThreshold || left < workLeft)
        {
            left = workLeft + edgeMargin;
        }
        else if (Math.Abs((left + width) - (workRight - edgeMargin)) <= snapThreshold || left + width > workRight)
        {
            left = workRight - width - edgeMargin;
        }

        if (Math.Abs(top - (workTop + edgeMargin)) <= snapThreshold || top < workTop)
        {
            top = workTop + edgeMargin;
        }
        else if (Math.Abs((top + height) - (workBottom - edgeMargin)) <= snapThreshold || top + height > workBottom)
        {
            top = workBottom - height - edgeMargin;
        }

        widget.Left = left;
        widget.Top = top;
    }

    public static void SaveFloatingWidgetPosition(Window widget, ISettingsStore settings)
    {
        settings.SetDouble(StorageKeys.App.FloatingWidgetLeft, widget.Left);
        settings.SetDouble(StorageKeys.App.FloatingWidgetTop, widget.Top);
        settings.SetDouble(StorageKeys.App.FloatingWidgetWidth, widget.Width);
        settings.SetDouble(StorageKeys.App.FloatingWidgetHeight, widget.Height);
    }

    public static double? LoadDockedWidgetWidth(ISettingsStore settings)
    {
        var saved = settings.GetDouble(StorageKeys.App.FloatingWidgetDockedWidth);
        return saved is double w ? Math.Clamp(w, MinDockedWidgetWidth, MaxDockedWidgetWidth) : null;
    }

    public static void SaveDockedWidgetWidth(double? width, ISettingsStore settings)
    {
        if (width is double w)
        {
            settings.SetDouble(StorageKeys.App.FloatingWidgetDockedWidth, Math.Clamp(w, MinDockedWidgetWidth, MaxDockedWidgetWidth));
        }
        else
        {
            settings.Remove(StorageKeys.App.FloatingWidgetDockedWidth);
        }
    }

    public static double? LoadTaskbarOffsetX(ISettingsStore settings) =>
        settings.GetDouble(StorageKeys.App.FloatingWidgetTaskbarOffsetX);

    public static void SaveTaskbarOffsetX(double? offsetX, ISettingsStore settings)
    {
        if (offsetX is double x)
        {
            settings.SetDouble(StorageKeys.App.FloatingWidgetTaskbarOffsetX, x);
        }
        else
        {
            settings.Remove(StorageKeys.App.FloatingWidgetTaskbarOffsetX);
        }
    }

    public static string? LoadTaskbarMonitor(ISettingsStore settings)
    {
        var raw = settings.GetString(StorageKeys.App.FloatingWidgetTaskbarMonitor);
        return string.IsNullOrWhiteSpace(raw) ? null : raw;
    }

    public static void SaveTaskbarMonitor(string? monitorDeviceName, ISettingsStore settings)
    {
        if (!string.IsNullOrWhiteSpace(monitorDeviceName))
        {
            settings.SetString(StorageKeys.App.FloatingWidgetTaskbarMonitor, monitorDeviceName);
        }
        else
        {
            settings.Remove(StorageKeys.App.FloatingWidgetTaskbarMonitor);
        }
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

    [DllImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")]
    private static extern int DwmSetWindowAttributeUInt(IntPtr hwnd, int attribute, ref uint pvAttribute, int cbAttribute);
}
