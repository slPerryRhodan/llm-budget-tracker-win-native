namespace LLMBudgetTracker.Core.Models;

/// <summary>
/// Physical pixel bounds and DPI scale factor for a single display monitor.
/// </summary>
public readonly record struct MonitorMetrics(
    LayoutRect PhysicalBounds,
    LayoutRect PhysicalWorkArea,
    double DpiScale)
{
    public double SafeDpiScale => DpiScale > 0.25 ? DpiScale : 1.0;

    /// <summary>
    /// Converts this monitor's physical work area into monitor-local DIPs.
    /// </summary>
    public LayoutRect DipWorkArea
    {
        get
        {
            var s = SafeDpiScale;
            return new LayoutRect(
                PhysicalWorkArea.Left / s,
                PhysicalWorkArea.Top / s,
                PhysicalWorkArea.Width / s,
                PhysicalWorkArea.Height / s);
        }
    }
}

/// <summary>
/// Pure, OS-agnostic multi-monitor & mixed-DPI geometry helpers for window visibility checks,
/// taskbar-anchored flyout placement, and hover tooltip positioning.
/// </summary>
public static class ScreenPlacementMath
{
    /// <summary>
    /// Checks whether a saved WPF DIP window rectangle intersects at least one monitor's work area
    /// (converted to DIPs using each monitor's DPI scale) with a minimum visible overlap.
    /// </summary>
    public static bool IsDipRectVisibleOnMonitors(
        LayoutRect dipRect,
        IReadOnlyList<MonitorMetrics> monitors,
        double minVisibleOverlapDip = 32.0)
    {
        if (dipRect.IsEmpty || monitors.Count == 0)
        {
            return false;
        }

        foreach (var monitor in monitors)
        {
            var work = monitor.DipWorkArea;
            var overlapW = Math.Min(dipRect.Right, work.Right) - Math.Max(dipRect.Left, work.Left);
            var overlapH = Math.Min(dipRect.Bottom, work.Bottom) - Math.Max(dipRect.Top, work.Top);
            var requiredW = Math.Min(minVisibleOverlapDip, dipRect.Width);
            var requiredH = Math.Min(minVisibleOverlapDip, dipRect.Height);
            if (overlapW >= requiredW && overlapH >= requiredH)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Computes clamped physical pixel (Left, Top) for a taskbar-anchored flyout centered near a cursor X coordinate.
    /// </summary>
    public static (int LeftPx, int TopPx) ComputeFlyoutPhysicalOriginNearPoint(
        int cursorPxX,
        LayoutRect screenPhysicalBounds,
        LayoutRect screenPhysicalWorkArea,
        int windowPxWidth,
        int windowPxHeight,
        int marginPx)
    {
        var minLeft = (int)Math.Round(screenPhysicalWorkArea.Left) + marginPx;
        var maxLeft = Math.Max(minLeft, (int)Math.Round(screenPhysicalWorkArea.Right) - windowPxWidth - marginPx);
        var left = Math.Clamp(cursorPxX - windowPxWidth / 2, minLeft, maxLeft);

        var workTop = (int)Math.Round(screenPhysicalWorkArea.Top);
        var workBottom = (int)Math.Round(screenPhysicalWorkArea.Bottom);
        var screenTop = (int)Math.Round(screenPhysicalBounds.Top);
        var isTaskbarTop = workTop > screenTop + 10;

        var top = isTaskbarTop
            ? workTop + marginPx
            : Math.Max(workTop + marginPx, workBottom - windowPxHeight - marginPx);

        return (left, top);
    }

    /// <summary>
    /// Computes clamped physical pixel (Left, Top) for a flyout anchored directly above (or below)
    /// a physical anchor rectangle (such as the docked or floating progress widget).
    /// </summary>
    public static (int LeftPx, int TopPx) ComputeFlyoutPhysicalOriginNearRect(
        LayoutRect anchorPhysicalRect,
        LayoutRect screenPhysicalBounds,
        LayoutRect screenPhysicalWorkArea,
        int windowPxWidth,
        int windowPxHeight,
        int marginPx)
    {
        var workLeft = (int)Math.Round(screenPhysicalWorkArea.Left);
        var workTop = (int)Math.Round(screenPhysicalWorkArea.Top);
        var workRight = (int)Math.Round(screenPhysicalWorkArea.Right);
        var workBottom = (int)Math.Round(screenPhysicalWorkArea.Bottom);
        var screenTop = (int)Math.Round(screenPhysicalBounds.Top);

        var minLeft = workLeft + marginPx;
        var maxLeft = Math.Max(minLeft, workRight - windowPxWidth - marginPx);
        var anchorCenterX = (int)Math.Round(anchorPhysicalRect.CenterX);
        var left = Math.Clamp(anchorCenterX - windowPxWidth / 2, minLeft, maxLeft);

        var isTaskbarTop = workTop > screenTop + 10;
        int top;
        if (isTaskbarTop && anchorPhysicalRect.Top <= workTop + marginPx)
        {
            top = Math.Max(workTop + marginPx, (int)Math.Round(anchorPhysicalRect.Bottom) + marginPx);
        }
        else if (anchorPhysicalRect.Top >= workBottom - marginPx)
        {
            top = Math.Max(workTop + marginPx, workBottom - windowPxHeight - marginPx);
        }
        else
        {
            var aboveTop = (int)Math.Round(anchorPhysicalRect.Top) - windowPxHeight - marginPx;
            top = aboveTop >= workTop + marginPx
                ? aboveTop
                : Math.Min(
                    Math.Max(workTop + marginPx, (int)Math.Round(anchorPhysicalRect.Bottom) + marginPx),
                    Math.Max(workTop + marginPx, workBottom - windowPxHeight - marginPx));
        }

        return (left, top);
    }

    /// <summary>
    /// Computes clamped physical pixel (Left, Top) for a tray hover tooltip near a physical cursor point.
    /// </summary>
    public static (int LeftPx, int TopPx) ComputeTooltipPhysicalOrigin(
        int cursorPxX,
        int cursorPxY,
        LayoutRect screenPhysicalBounds,
        LayoutRect screenPhysicalWorkArea,
        int tooltipPxWidth,
        int tooltipPxHeight,
        int edgeMarginPx,
        int cursorOffsetPx)
    {
        var screenLeft = (int)Math.Round(screenPhysicalBounds.Left);
        var screenTop = (int)Math.Round(screenPhysicalBounds.Top);
        var screenRight = (int)Math.Round(screenPhysicalBounds.Right);
        var screenBottom = (int)Math.Round(screenPhysicalBounds.Bottom);
        var workTop = (int)Math.Round(screenPhysicalWorkArea.Top);
        var workBottom = (int)Math.Round(screenPhysicalWorkArea.Bottom);

        var minLeft = screenLeft + edgeMarginPx;
        var maxLeft = Math.Max(minLeft, screenRight - tooltipPxWidth - edgeMarginPx);
        var left = Math.Clamp(cursorPxX - tooltipPxWidth / 2, minLeft, maxLeft);

        int top;
        if (cursorPxY >= workBottom - edgeMarginPx)
        {
            top = workBottom - tooltipPxHeight - edgeMarginPx;
        }
        else if (cursorPxY <= workTop + edgeMarginPx && workTop > screenTop + 10)
        {
            top = workTop + edgeMarginPx;
        }
        else
        {
            top = cursorPxY - tooltipPxHeight - cursorOffsetPx;
            if (top < screenTop + edgeMarginPx)
            {
                top = Math.Min(screenBottom - tooltipPxHeight - edgeMarginPx, cursorPxY + cursorOffsetPx);
            }
        }

        var minTop = screenTop + edgeMarginPx;
        var maxTop = Math.Max(minTop, screenBottom - tooltipPxHeight - edgeMarginPx);
        return (left, Math.Clamp(top, minTop, maxTop));
    }

    /// <summary>
    /// Clamps a DIP window origin into <paramref name="dipWorkArea"/> only when the rectangle
    /// overflows past an edge (for example, when a floating widget expands into a wider horizontal strip).
    /// </summary>
    public static (double Left, double Top) ClampDipRectOriginToWorkArea(
        LayoutRect dipRect,
        LayoutRect dipWorkArea,
        double edgeMargin = 6.0)
    {
        if (dipWorkArea.IsEmpty)
        {
            return (dipRect.Left, dipRect.Top);
        }

        var minLeft = dipWorkArea.Left + edgeMargin;
        var maxLeft = Math.Max(minLeft, dipWorkArea.Right - dipRect.Width - edgeMargin);
        var left = dipRect.Left < dipWorkArea.Left
            ? minLeft
            : dipRect.Right > dipWorkArea.Right
                ? maxLeft
                : dipRect.Left;

        var minTop = dipWorkArea.Top + edgeMargin;
        var maxTop = Math.Max(minTop, dipWorkArea.Bottom - dipRect.Height - edgeMargin);
        var top = dipRect.Top < dipWorkArea.Top
            ? minTop
            : dipRect.Bottom > dipWorkArea.Bottom
                ? maxTop
                : dipRect.Top;

        return (left, top);
    }
}
