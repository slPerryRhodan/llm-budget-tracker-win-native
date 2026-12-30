using LLMBudgetTracker.Core.Models;
using Xunit;

namespace LLMBudgetTracker.Tests;

public sealed class ScreenPlacementTests
{
    [Fact]
    public void IsDipRectVisibleOnMonitors_RejectsOffscreenDipOnHighDpiMonitor()
    {
        // 1920x1080 physical monitor at 150% DPI -> 1280x720 DIP work area
        var monitors = new[]
        {
            new MonitorMetrics(
                PhysicalBounds: new LayoutRect(0, 0, 1920, 1080),
                PhysicalWorkArea: new LayoutRect(0, 0, 1920, 1020),
                DpiScale: 1.5)
        };

        // Valid DIP rect inside 1280x680
        Assert.True(ScreenPlacementMath.IsDipRectVisibleOnMonitors(new LayoutRect(400, 200, 760, 600), monitors));

        // Previously falsely accepted when DIPs were compared directly against 1920x1020 physical pixels
        Assert.False(ScreenPlacementMath.IsDipRectVisibleOnMonitors(new LayoutRect(1400, 100, 760, 600), monitors));
    }

    [Fact]
    public void IsDipRectVisibleOnMonitors_SupportsMixedDpiMultiMonitor()
    {
        var monitors = new[]
        {
            new MonitorMetrics(
                PhysicalBounds: new LayoutRect(0, 0, 1920, 1080),
                PhysicalWorkArea: new LayoutRect(0, 0, 1920, 1032),
                DpiScale: 1.0),
            new MonitorMetrics(
                PhysicalBounds: new LayoutRect(1920, 0, 2560, 1440),
                PhysicalWorkArea: new LayoutRect(1920, 0, 2560, 1368),
                DpiScale: 1.5)
        };

        // Secondary monitor DIP space is [1280..2986.6, 0..912]
        Assert.True(ScreenPlacementMath.IsDipRectVisibleOnMonitors(new LayoutRect(2100, 200, 600, 400), monitors));
        Assert.False(ScreenPlacementMath.IsDipRectVisibleOnMonitors(new LayoutRect(-1200, 100, 600, 400), monitors));
    }

    [Fact]
    public void ComputeFlyoutPhysicalOriginNearPoint_ClampsWithinSecondaryHighDpiMonitor()
    {
        var bounds = new LayoutRect(1920, 0, 2560, 1440);
        var work = new LayoutRect(1920, 0, 2560, 1368);

        var (leftPx, topPx) = ScreenPlacementMath.ComputeFlyoutPhysicalOriginNearPoint(
            cursorPxX: 4440,
            screenPhysicalBounds: bounds,
            screenPhysicalWorkArea: work,
            windowPxWidth: 705,
            windowPxHeight: 900,
            marginPx: 18);

        Assert.Equal(4480 - 705 - 18, leftPx);
        Assert.Equal(1368 - 900 - 18, topPx);
    }

    [Fact]
    public void ComputeTooltipPhysicalOrigin_PlacesAboveBottomTaskbarAndBelowTopTaskbar()
    {
        var bottomBounds = new LayoutRect(0, 0, 3840, 2160);
        var bottomWork = new LayoutRect(0, 0, 3840, 2064);
        var (leftBottom, topBottom) = ScreenPlacementMath.ComputeTooltipPhysicalOrigin(
            cursorPxX: 3700,
            cursorPxY: 2110,
            screenPhysicalBounds: bottomBounds,
            screenPhysicalWorkArea: bottomWork,
            tooltipPxWidth: 440,
            tooltipPxHeight: 220,
            edgeMarginPx: 12,
            cursorOffsetPx: 36);

        Assert.Equal(3840 - 440 - 12, leftBottom);
        Assert.Equal(2064 - 220 - 12, topBottom);

        var topBounds = new LayoutRect(0, 0, 1920, 1080);
        var topWork = new LayoutRect(0, 48, 1920, 1032);
        var (_, topForTopTaskbar) = ScreenPlacementMath.ComputeTooltipPhysicalOrigin(
            cursorPxX: 1800,
            cursorPxY: 24,
            screenPhysicalBounds: topBounds,
            screenPhysicalWorkArea: topWork,
            tooltipPxWidth: 220,
            tooltipPxHeight: 120,
            edgeMarginPx: 6,
            cursorOffsetPx: 18);

        Assert.Equal(54, topForTopTaskbar);
    }

    [Fact]
    public void ClampDipRectOriginToWorkArea_PreservesInBoundsOriginAndClampsOverflow()
    {
        var work = new LayoutRect(0, 0, 1280, 680);

        // Already inside work area -> origin stays unchanged
        var (keptLeft, keptTop) = ScreenPlacementMath.ClampDipRectOriginToWorkArea(
            new LayoutRect(400, 200, 300, 28),
            work,
            edgeMargin: 6);
        Assert.Equal(400, keptLeft);
        Assert.Equal(200, keptTop);

        // Expanding into a wider horizontal strip near right edge -> shifts left cleanly
        var (clampedLeft, clampedTop) = ScreenPlacementMath.ClampDipRectOriginToWorkArea(
            new LayoutRect(1140, 660, 360, 28),
            work,
            edgeMargin: 6);
        Assert.Equal(1280 - 360 - 6, clampedLeft);
        Assert.Equal(680 - 28 - 6, clampedTop);

        // Overflowing top-left -> clamps inside margin
        var (minLeft, minTop) = ScreenPlacementMath.ClampDipRectOriginToWorkArea(
            new LayoutRect(-20, -10, 180, 28),
            work,
            edgeMargin: 6);
        Assert.Equal(6, minLeft);
        Assert.Equal(6, minTop);
    }
}
