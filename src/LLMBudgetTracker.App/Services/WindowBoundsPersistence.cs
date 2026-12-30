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
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint MonitorDefaultToNearest = 2;
    private const int MdtEffectiveDpi = 0;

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
        window.Closing += (_, _) => SaveBounds();
    }

    /// <summary>
    /// Moves a window to an exact physical pixel origin on any monitor (mixed-DPI safe),
    /// falling back to target-monitor DIP coordinates if the HWND has not been created yet.
    /// </summary>
    public static void MoveWindowPhysical(Window window, int leftPx, int topPx, double targetDpiScale)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero)
        {
            _ = SetWindowPos(hwnd, IntPtr.Zero, leftPx, topPx, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
            return;
        }

        var scale = targetDpiScale > 0.25 ? targetDpiScale : 1.0;
        window.Left = leftPx / scale;
        window.Top = topPx / scale;
    }

    /// <summary>
    /// Resolves the effective DPI scale factor (e.g. 1.0, 1.25, 1.5, 2.0) for a given WinForms Screen.
    /// </summary>
    public static double GetDpiScaleForScreen(Forms.Screen screen)
    {
        try
        {
            var center = new NativePoint
            {
                X = screen.Bounds.Left + screen.Bounds.Width / 2,
                Y = screen.Bounds.Top + screen.Bounds.Height / 2
            };
            var hMonitor = MonitorFromPoint(center, MonitorDefaultToNearest);
            if (hMonitor != IntPtr.Zero && GetDpiForMonitor(hMonitor, MdtEffectiveDpi, out var dpiX, out _) == 0 && dpiX >= 96)
            {
                return dpiX / 96.0;
            }
        }
        catch
        {
        }

        return 1.0;
    }

    /// <summary>
    /// Positions a flyout popover near the Windows taskbar notification area on the active screen
    /// using physical pixel coordinates and the target monitor's DPI scale.
    /// </summary>
    public static void PositionNearTaskbar(Window popover)
    {
        var cursor = Forms.Control.MousePosition;
        var screen = Forms.Screen.FromPoint(cursor);
        var scale = GetDpiScaleForScreen(screen);

        var widthDip = popover.ActualWidth > 0 ? popover.ActualWidth : popover.Width;
        var heightDip = popover.ActualHeight > 0 ? popover.ActualHeight : popover.MaxHeight;
        var widthPx = Math.Max(1, (int)Math.Round(widthDip * scale));
        var heightPx = Math.Max(1, (int)Math.Round(heightDip * scale));
        var marginPx = (int)Math.Round(12.0 * scale);

        var (leftPx, topPx) = ScreenPlacementMath.ComputeFlyoutPhysicalOriginNearPoint(
            cursorPxX: cursor.X,
            screenPhysicalBounds: ToLayoutRect(screen.Bounds),
            screenPhysicalWorkArea: ToLayoutRect(screen.WorkingArea),
            windowPxWidth: widthPx,
            windowPxHeight: heightPx,
            marginPx: marginPx);

        MoveWindowPhysical(popover, leftPx, topPx, scale);
    }

    /// <summary>
    /// Positions a flyout popover anchored directly above (or below, for a top taskbar)
    /// the given screen DIP rectangle (such as the docked or floating widget).
    /// </summary>
    public static void PositionNearRect(Window popover, Rect anchorDip)
    {
        var sourceScale = GetDpiScale(popover);
        var anchorPhys = new LayoutRect(
            anchorDip.Left * sourceScale.X,
            anchorDip.Top * sourceScale.Y,
            anchorDip.Width * sourceScale.X,
            anchorDip.Height * sourceScale.Y);
        var centerPx = new System.Drawing.Point(
            (int)Math.Round(anchorPhys.CenterX),
            (int)Math.Round(anchorPhys.CenterY));
        var screen = Forms.Screen.FromPoint(centerPx);
        var scale = GetDpiScaleForScreen(screen);

        var widthDip = popover.ActualWidth > 0 ? popover.ActualWidth : popover.Width;
        var heightDip = popover.ActualHeight > 0 ? popover.ActualHeight : popover.MaxHeight;
        var widthPx = Math.Max(1, (int)Math.Round(widthDip * scale));
        var heightPx = Math.Max(1, (int)Math.Round(heightDip * scale));
        var marginPx = (int)Math.Round(10.0 * scale);

        var (leftPx, topPx) = ScreenPlacementMath.ComputeFlyoutPhysicalOriginNearRect(
            anchorPhysicalRect: anchorPhys,
            screenPhysicalBounds: ToLayoutRect(screen.Bounds),
            screenPhysicalWorkArea: ToLayoutRect(screen.WorkingArea),
            windowPxWidth: widthPx,
            windowPxHeight: heightPx,
            marginPx: marginPx);

        MoveWindowPhysical(popover, leftPx, topPx, scale);
    }

    public const double DefaultFloatingWidgetWidth = 118;
    public const double MinFloatingWidgetWidth = 72;
    public const double MaxFloatingWidgetWidth = 680;
    public const double DefaultFloatingWidgetHeight = 24;
    public const double DefaultFloatingHorizontalHeight = 28;
    public const double MinFloatingWidgetHeight = 18;
    public const double MaxFloatingWidgetHeight = 180;
    public const double MinDockedWidgetWidth = 76;
    public const double MaxDockedWidgetWidth = 680;

    public static (double? Width, double? Height) LoadFloatingWidgetSize(
        ISettingsStore settings,
        FloatingWidgetLayoutMode layout)
    {
        var widthKey = layout == FloatingWidgetLayoutMode.HorizontalStrip
            ? StorageKeys.App.FloatingWidgetHorizontalWidth
            : StorageKeys.App.FloatingWidgetWidth;
        var heightKey = layout == FloatingWidgetLayoutMode.HorizontalStrip
            ? StorageKeys.App.FloatingWidgetHorizontalHeight
            : StorageKeys.App.FloatingWidgetHeight;

        var savedWidth = settings.GetDouble(widthKey);
        var savedHeight = settings.GetDouble(heightKey);
        return (
            savedWidth is double w ? Math.Clamp(w, MinFloatingWidgetWidth, MaxFloatingWidgetWidth) : null,
            savedHeight is double h ? Math.Clamp(h, MinFloatingWidgetHeight, MaxFloatingWidgetHeight) : null);
    }

    public static void SaveFloatingWidgetSize(
        double width,
        double height,
        ISettingsStore settings,
        FloatingWidgetLayoutMode layout)
    {
        var widthKey = layout == FloatingWidgetLayoutMode.HorizontalStrip
            ? StorageKeys.App.FloatingWidgetHorizontalWidth
            : StorageKeys.App.FloatingWidgetWidth;
        var heightKey = layout == FloatingWidgetLayoutMode.HorizontalStrip
            ? StorageKeys.App.FloatingWidgetHorizontalHeight
            : StorageKeys.App.FloatingWidgetHeight;

        settings.SetDouble(widthKey, Math.Clamp(width, MinFloatingWidgetWidth, MaxFloatingWidgetWidth));
        settings.SetDouble(heightKey, Math.Clamp(height, MinFloatingWidgetHeight, MaxFloatingWidgetHeight));
    }

    public static void RestoreFloatingWidgetPosition(
        Window widget,
        ISettingsStore settings,
        FloatingWidgetLayoutMode layout = FloatingWidgetLayoutMode.VerticalStack,
        double? fallbackWidth = null,
        double? fallbackHeight = null)
    {
        var (savedWidth, savedHeight) = LoadFloatingWidgetSize(settings, layout);
        var defaultWidth = fallbackWidth ?? DefaultFloatingWidgetWidth;
        var defaultHeight = fallbackHeight ?? (layout == FloatingWidgetLayoutMode.HorizontalStrip
            ? DefaultFloatingHorizontalHeight
            : DefaultFloatingWidgetHeight);

        widget.Width = Math.Clamp(savedWidth ?? defaultWidth, MinFloatingWidgetWidth, MaxFloatingWidgetWidth);
        widget.Height = Math.Clamp(savedHeight ?? defaultHeight, MinFloatingWidgetHeight, MaxFloatingWidgetHeight);

        var savedLeft = settings.GetDouble(StorageKeys.App.FloatingWidgetLeft);
        var savedTop = settings.GetDouble(StorageKeys.App.FloatingWidgetTop);
        if (savedLeft is not null && savedTop is not null &&
            IsVisibleOnAnyScreen(savedLeft.Value, savedTop.Value, widget.Width, widget.Height))
        {
            widget.Left = savedLeft.Value;
            widget.Top = savedTop.Value;
            ClampFloatingWidgetToWorkArea(widget);
            return;
        }

        var work = SystemParameters.WorkArea;
        widget.Left = Math.Max(work.Left + 6, work.Right - widget.Width - 16);
        widget.Top = Math.Max(work.Top + 6, work.Bottom - widget.Height - 16);
    }

    public static void ClampFloatingWidgetToWorkArea(Window widget, double edgeMargin = 6)
    {
        var windowDpi = GetDpiScale(widget);
        var width = widget.ActualWidth > 0 ? widget.ActualWidth : widget.Width;
        var height = widget.ActualHeight > 0 ? widget.ActualHeight : widget.Height;
        var centerPx = new System.Drawing.Point(
            (int)Math.Round((widget.Left + width / 2.0) * windowDpi.X),
            (int)Math.Round((widget.Top + height / 2.0) * windowDpi.Y));
        var screen = Forms.Screen.FromPoint(centerPx);
        var scale = GetDpiScaleForScreen(screen);
        var dipWork = new LayoutRect(
            screen.WorkingArea.Left / scale,
            screen.WorkingArea.Top / scale,
            screen.WorkingArea.Width / scale,
            screen.WorkingArea.Height / scale);

        var (clampedLeft, clampedTop) = ScreenPlacementMath.ClampDipRectOriginToWorkArea(
            new LayoutRect(widget.Left, widget.Top, width, height),
            dipWork,
            edgeMargin);

        widget.Left = clampedLeft;
        widget.Top = clampedTop;
    }

    public static void SnapFloatingWidgetToScreenEdges(Window widget, double snapThreshold = 14, double edgeMargin = 6)
    {
        var windowDpi = GetDpiScale(widget);
        var centerPx = new System.Drawing.Point(
            (int)Math.Round((widget.Left + widget.Width / 2.0) * windowDpi.X),
            (int)Math.Round((widget.Top + widget.Height / 2.0) * windowDpi.Y));
        var screen = Forms.Screen.FromPoint(centerPx);
        var scale = GetDpiScaleForScreen(screen);

        var workLeft = screen.WorkingArea.Left / scale;
        var workTop = screen.WorkingArea.Top / scale;
        var workRight = screen.WorkingArea.Right / scale;
        var workBottom = screen.WorkingArea.Bottom / scale;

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

    public static void SaveFloatingWidgetPosition(
        Window widget,
        ISettingsStore settings,
        FloatingWidgetLayoutMode layout = FloatingWidgetLayoutMode.VerticalStack)
    {
        settings.SetDouble(StorageKeys.App.FloatingWidgetLeft, widget.Left);
        settings.SetDouble(StorageKeys.App.FloatingWidgetTop, widget.Top);
        SaveFloatingWidgetSize(widget.Width, widget.Height, settings, layout);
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
        var monitors = Forms.Screen.AllScreens
            .Select(s => new MonitorMetrics(
                ToLayoutRect(s.Bounds),
                ToLayoutRect(s.WorkingArea),
                GetDpiScaleForScreen(s)))
            .ToList();

        return ScreenPlacementMath.IsDipRectVisibleOnMonitors(
            new LayoutRect(left, top, Math.Max(width, 50), Math.Max(height, 50)),
            monitors);
    }

    private static LayoutRect ToLayoutRect(System.Drawing.Rectangle r) =>
        new(r.Left, r.Top, r.Width, r.Height);

    private static (double X, double Y) GetDpiScale(Visual visual)
    {
        var source = PresentationSource.FromVisual(visual);
        if (source?.CompositionTarget is not null)
        {
            return (source.CompositionTarget.TransformToDevice.M11, source.CompositionTarget.TransformToDevice.M22);
        }

        return (1.0, 1.0);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint pt, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")]
    private static extern int DwmSetWindowAttributeUInt(IntPtr hwnd, int attribute, ref uint pvAttribute, int cbAttribute);
}
