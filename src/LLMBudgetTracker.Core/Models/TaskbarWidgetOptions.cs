using LLMBudgetTracker.Core.Services;

namespace LLMBudgetTracker.Core.Models;

/// <summary>
/// Controls how multiple metrics are arranged while the widget is in free-floating window mode.
/// </summary>
public enum FloatingWidgetLayoutMode
{
    VerticalStack,
    HorizontalStrip
}

/// <summary>
/// Controls how multiple metrics are arranged while the widget is docked inside the taskbar.
/// </summary>
public enum TaskbarWidgetLayoutMode
{
    HorizontalStrip,
    CompactStack
}

/// <summary>
/// Controls the visual container style for the progress bar widget (floating or docked).
/// </summary>
public enum DockedWidgetVisualStyle
{
    NativeTaskbarBlend,
    SmokedGlassPill
}

public static class FloatingWidgetLayoutModeExtensions
{
    public static string ToStorageValue(this FloatingWidgetLayoutMode mode) => mode switch
    {
        FloatingWidgetLayoutMode.HorizontalStrip => "horizontalStrip",
        FloatingWidgetLayoutMode.VerticalStack => "verticalStack",
        _ => "verticalStack"
    };

    public static string Label(this FloatingWidgetLayoutMode mode) => mode switch
    {
        FloatingWidgetLayoutMode.HorizontalStrip => "Horizontal strip",
        FloatingWidgetLayoutMode.VerticalStack => "Row stack",
        _ => "Row stack"
    };

    public static FloatingWidgetLayoutMode Parse(string? storedValue) => storedValue switch
    {
        "horizontalStrip" => FloatingWidgetLayoutMode.HorizontalStrip,
        "verticalStack" => FloatingWidgetLayoutMode.VerticalStack,
        _ => FloatingWidgetLayoutMode.VerticalStack
    };

    public static FloatingWidgetLayoutMode Load(ISettingsStore store) =>
        Parse(store.GetString(StorageKeys.App.FloatingWidgetLayout));

    public static void Save(this FloatingWidgetLayoutMode mode, ISettingsStore store) =>
        store.SetString(StorageKeys.App.FloatingWidgetLayout, mode.ToStorageValue());
}

public static class TaskbarWidgetLayoutModeExtensions
{
    public static string ToStorageValue(this TaskbarWidgetLayoutMode mode) => mode switch
    {
        TaskbarWidgetLayoutMode.HorizontalStrip => "horizontalStrip",
        TaskbarWidgetLayoutMode.CompactStack => "compactStack",
        _ => "horizontalStrip"
    };

    public static string Label(this TaskbarWidgetLayoutMode mode) => mode switch
    {
        TaskbarWidgetLayoutMode.HorizontalStrip => "Horizontal strip",
        TaskbarWidgetLayoutMode.CompactStack => "Compact 2-row stack",
        _ => "Horizontal strip"
    };

    public static TaskbarWidgetLayoutMode Parse(string? storedValue) => storedValue switch
    {
        "compactStack" => TaskbarWidgetLayoutMode.CompactStack,
        "horizontalStrip" => TaskbarWidgetLayoutMode.HorizontalStrip,
        _ => TaskbarWidgetLayoutMode.HorizontalStrip
    };

    public static TaskbarWidgetLayoutMode Load(ISettingsStore store) =>
        Parse(store.GetString(StorageKeys.App.FloatingWidgetTaskbarLayout));

    public static void Save(this TaskbarWidgetLayoutMode mode, ISettingsStore store) =>
        store.SetString(StorageKeys.App.FloatingWidgetTaskbarLayout, mode.ToStorageValue());
}

public static class DockedWidgetVisualStyleExtensions
{
    public static string ToStorageValue(this DockedWidgetVisualStyle style) => style switch
    {
        DockedWidgetVisualStyle.NativeTaskbarBlend => "nativeBlend",
        DockedWidgetVisualStyle.SmokedGlassPill => "smokedGlass",
        _ => "nativeBlend"
    };

    public static string Label(this DockedWidgetVisualStyle style) => style switch
    {
        DockedWidgetVisualStyle.NativeTaskbarBlend => "Borderless blend",
        DockedWidgetVisualStyle.SmokedGlassPill => "Smoked glass pill",
        _ => "Borderless blend"
    };

    public static DockedWidgetVisualStyle Parse(
        string? storedValue,
        DockedWidgetVisualStyle defaultStyle = DockedWidgetVisualStyle.NativeTaskbarBlend) => storedValue switch
    {
        "smokedGlass" => DockedWidgetVisualStyle.SmokedGlassPill,
        "nativeBlend" => DockedWidgetVisualStyle.NativeTaskbarBlend,
        _ => defaultStyle
    };

    public static DockedWidgetVisualStyle Load(ISettingsStore store) =>
        Parse(store.GetString(StorageKeys.App.FloatingWidgetDockedStyle), DockedWidgetVisualStyle.NativeTaskbarBlend);

    public static void Save(this DockedWidgetVisualStyle style, ISettingsStore store) =>
        store.SetString(StorageKeys.App.FloatingWidgetDockedStyle, style.ToStorageValue());

    public static DockedWidgetVisualStyle LoadFloating(ISettingsStore store) =>
        Parse(store.GetString(StorageKeys.App.FloatingWidgetVisualStyle), DockedWidgetVisualStyle.SmokedGlassPill);

    public static void SaveFloating(this DockedWidgetVisualStyle style, ISettingsStore store) =>
        store.SetString(StorageKeys.App.FloatingWidgetVisualStyle, style.ToStorageValue());
}

/// <summary>
/// OS-agnostic axis-aligned rectangle (in DIPs or screen pixels, consistently per call).
/// </summary>
public readonly record struct LayoutRect(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
    public double CenterX => Left + Width / 2.0;
    public double CenterY => Top + Height / 2.0;
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public bool ContainsPoint(double x, double y) =>
        !IsEmpty && x >= Left && x <= Right && y >= Top && y <= Bottom;

    public bool Intersects(LayoutRect other) =>
        !IsEmpty && !other.IsEmpty &&
        Left < other.Right && Right > other.Left &&
        Top < other.Bottom && Bottom > other.Top;
}

/// <summary>
/// Pure geometry calculations for docking, auto-positioning in empty taskbar gaps,
/// manual horizontal clamping, and drag-to-dock / drag-to-undock transitions.
/// </summary>
public static class TaskbarPlacementPolicy
{
    public const double HorizontalGapPadding = 8.0;
    public const double EdgePadding = 8.0;
    public const double VerticalMargin = 5.0;
    public const double MinDockedHeight = 26.0;
    public const double MaxDockedHeight = 44.0;
    public const double UndockVerticalThreshold = 28.0;

    /// <summary>
    /// Computes the docked height and vertical top position centered inside a horizontal taskbar.
    /// </summary>
    public static (double Top, double Height) ComputeVerticalFit(LayoutRect taskbarRect)
    {
        var usable = Math.Max(MinDockedHeight, taskbarRect.Height - VerticalMargin * 2.0);
        var height = Math.Clamp(usable, MinDockedHeight, Math.Min(MaxDockedHeight, Math.Max(MinDockedHeight, taskbarRect.Height - 4.0)));
        var top = taskbarRect.Top + Math.Max(0.0, (taskbarRect.Height - height) / 2.0);
        return (top, height);
    }

    /// <summary>
    /// Finds the best empty horizontal slot on the taskbar for a widget of <paramref name="widgetWidth"/>.
    /// Prefers the empty gap immediately to the left of the system tray (rightmost occupied cluster);
    /// otherwise picks the rightmost gap that fits, or the widest available gap.
    /// </summary>
    public static double ComputeAutoHorizontalLeft(
        LayoutRect taskbarRect,
        IReadOnlyList<LayoutRect> occupiedRects,
        double widgetWidth,
        double? systemTrayLeft = null)
    {
        var minX = taskbarRect.Left + EdgePadding;
        var maxX = Math.Max(minX, taskbarRect.Right - widgetWidth - EdgePadding);
        if (maxX <= minX)
        {
            return minX;
        }

        // Build sorted, merged occupied horizontal spans clipped to the taskbar.
        var spans = new List<(double Start, double End)>();
        foreach (var rect in occupiedRects)
        {
            if (rect.IsEmpty) continue;
            var s = Math.Max(taskbarRect.Left, rect.Left);
            var e = Math.Min(taskbarRect.Right, rect.Right);
            if (e - s < 2.0) continue;
            // Ignore full-bar container spans that cover >= 90% of the taskbar width.
            if (e - s >= taskbarRect.Width * 0.90) continue;
            spans.Add((s, e));
        }

        if (spans.Count == 0)
        {
            if (systemTrayLeft is double trayLeft)
            {
                return Math.Clamp(trayLeft - widgetWidth - HorizontalGapPadding, minX, maxX);
            }

            return maxX;
        }

        spans.Sort((a, b) => a.Start.CompareTo(b.Start));
        var merged = new List<(double Start, double End)>();
        foreach (var span in spans)
        {
            if (merged.Count == 0 || span.Start > merged[^1].End + 4.0)
            {
                merged.Add(span);
            }
            else
            {
                merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, span.End));
            }
        }

        // Enumerate free gaps between merged occupied spans.
        var gaps = new List<(double Start, double End)>();
        var cursor = taskbarRect.Left + EdgePadding;
        foreach (var span in merged)
        {
            var gapEnd = span.Start - HorizontalGapPadding;
            if (gapEnd > cursor)
            {
                gaps.Add((cursor, gapEnd));
            }

            cursor = Math.Max(cursor, span.End + HorizontalGapPadding);
        }

        var trailingEnd = taskbarRect.Right - EdgePadding;
        if (trailingEnd > cursor)
        {
            gaps.Add((cursor, trailingEnd));
        }

        // 1. Prefer the gap directly to the left of the system tray if it fits.
        if (systemTrayLeft is double preferredRightBoundary)
        {
            var trayGap = gaps
                .Where(g => g.End <= preferredRightBoundary + 4.0 && (g.End - g.Start) >= widgetWidth)
                .OrderByDescending(g => g.End)
                .FirstOrDefault();
            if (trayGap.End > trayGap.Start)
            {
                return Math.Clamp(trayGap.End - widgetWidth, minX, maxX);
            }
        }

        // 2. Otherwise pick the rightmost gap that comfortably fits the widget.
        var fittingRightmost = gaps
            .Where(g => (g.End - g.Start) >= widgetWidth)
            .OrderByDescending(g => g.End)
            .FirstOrDefault();
        if (fittingRightmost.End > fittingRightmost.Start)
        {
            return Math.Clamp(fittingRightmost.End - widgetWidth, minX, maxX);
        }

        // 3. Fallback: center in the widest gap, or anchor just left of tray.
        if (gaps.Count > 0)
        {
            var widest = gaps.OrderByDescending(g => g.End - g.Start).First();
            return Math.Clamp(widest.Start + Math.Max(0.0, (widest.End - widest.Start - widgetWidth) / 2.0), minX, maxX);
        }

        if (systemTrayLeft is double fallbackTrayLeft)
        {
            return Math.Clamp(fallbackTrayLeft - widgetWidth - HorizontalGapPadding, minX, maxX);
        }

        return maxX;
    }

    /// <summary>
    /// Clamps a manual horizontal offset (relative to taskbar Left) so the widget stays inside the taskbar.
    /// </summary>
    public static double ClampHorizontalOffset(LayoutRect taskbarRect, double offsetFromLeft, double widgetWidth)
    {
        var maxOffset = Math.Max(EdgePadding, taskbarRect.Width - widgetWidth - EdgePadding);
        return Math.Clamp(offsetFromLeft, EdgePadding, maxOffset);
    }

    /// <summary>
    /// Returns true if a dragged floating widget's center or majority vertical position landed on a taskbar.
    /// </summary>
    public static bool ShouldDockOnRelease(LayoutRect widgetRect, LayoutRect taskbarRect)
    {
        if (widgetRect.IsEmpty || taskbarRect.IsEmpty) return false;
        return taskbarRect.ContainsPoint(widgetRect.CenterX, widgetRect.CenterY);
    }

    /// <summary>
    /// Returns true if a docked widget was dragged vertically far enough away from its taskbar to undock.
    /// </summary>
    public static bool ShouldUndockFromTaskbar(double cursorScreenY, LayoutRect taskbarRect)
    {
        if (taskbarRect.IsEmpty) return false;
        var verticalDistance = cursorScreenY < taskbarRect.Top
            ? taskbarRect.Top - cursorScreenY
            : cursorScreenY > taskbarRect.Bottom
                ? cursorScreenY - taskbarRect.Bottom
                : 0.0;
        return verticalDistance >= UndockVerticalThreshold;
    }
}
