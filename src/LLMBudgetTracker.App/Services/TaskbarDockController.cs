using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Threading;
using LLMBudgetTracker.Core.Models;
using Forms = System.Windows.Forms;

namespace LLMBudgetTracker.App.Services;

/// <summary>
/// Snapshot of a Windows taskbar (primary Shell_TrayWnd or secondary Shell_SecondaryTrayWnd)
/// with both physical pixel and local DIP coordinates.
/// </summary>
public sealed record TaskbarDescriptor(
    IntPtr Handle,
    string MonitorDeviceName,
    bool IsPrimary,
    double DpiScale,
    LayoutRect PhysicalRect,
    LayoutRect DipRect,
    LayoutRect MonitorPhysicalBounds,
    bool IsHorizontal,
    bool IsCollapsedOrHidden);

/// <summary>
/// Manages native Win32 taskbar docking for FloatingWidgetWindow:
/// - Discovers primary (Shell_TrayWnd) and secondary (Shell_SecondaryTrayWnd) taskbars across monitors
/// - Finds empty horizontal taskbar slots via Win32 child windows + UI Automation
/// - Maintains WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE and Z-order above Shell_TrayWnd
/// - Handles Explorer restarts (TaskbarCreated), foreground changes (SetWinEventHook),
///   fullscreen apps, and auto-hide taskbars without flickering.
/// </summary>
public sealed class TaskbarDockController : IDisposable
{
    private const int GwlExStyle = -20;
    private const int GwlpHwndParent = -8;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    private static readonly IntPtr HwndTopMost = new(-1);
    private static readonly IntPtr HwndNoTopMost = new(-2);
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const uint SwpNoSendChanging = 0x0400;

    private const uint GwHwndPrev = 3;
    private const uint EventSystemForeground = 0x0003;
    private const uint EventObjectLocationChange = 0x800B;
    private const uint WineventOutOfContext = 0x0000;
    private const uint WineventSkipOwnProcess = 0x0002;

    private const int DwmwaExtendedFrameBounds = 9;

    private readonly Window _window;
    private readonly DispatcherTimer _reconcileTimer;
    private readonly DispatcherTimer _eventDebounceTimer;
    private readonly uint _ownProcessId;

    private IntPtr _hwnd;
    private IntPtr _ownedTaskbarHwnd;
    private HwndSource? _hwndSource;
    private uint _taskbarCreatedMessage;
    private IntPtr _foregroundHook;
    private IntPtr _locationHook;
    private WinEventDelegate? _winEventProc;

    private bool _isDocked;
    private bool _isSuspended;
    private bool _isHiddenByEnvironment;
    private bool _disposed;

    private string? _targetMonitorDeviceName;
    private double? _customOffsetXDip;
    private Func<double, double>? _widthProvider;
    private Action<TaskbarDescriptor, double, double>? _onDockedGeometryChanged;

    // Short-lived cache for UIA occupied taskbar spans so we never block the UI thread on UIA IPC.
    private readonly object _uiaCacheLock = new();
    private IntPtr _cachedUiaTaskbarHwnd;
    private DateTime _cachedUiaTimestamp = DateTime.MinValue;
    private IReadOnlyList<LayoutRect> _cachedOccupiedDip = [];
    private double? _cachedSystemTrayLeftDip;
    private int _uiaProbeRunning;

    public TaskbarDescriptor? ActiveTaskbar { get; private set; }
    public bool IsHiddenByEnvironment => _isHiddenByEnvironment;

    public TaskbarDockController(Window window)
    {
        _window = window;
        _ownProcessId = (uint)Environment.ProcessId;

        _reconcileTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(450)
        };
        _reconcileTimer.Tick += (_, _) => ReconcileNow(forceLayout: false);

        _eventDebounceTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(60)
        };
        _eventDebounceTimer.Tick += (_, _) =>
        {
            _eventDebounceTimer.Stop();
            ReconcileNow(forceLayout: false);
        };
    }

    public void Attach()
    {
        if (_hwnd != IntPtr.Zero) return;

        _hwnd = new WindowInteropHelper(_window).Handle;
        if (_hwnd == IntPtr.Zero) return;

        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");
        _hwndSource?.AddHook(WndProcHook);

        ApplyExtendedStyles();
        InstallWinEventHooks();

        if (_isDocked)
        {
            _reconcileTimer.Start();
            ReconcileNow(forceLayout: true);
        }
    }

    public void Configure(
        bool isDocked,
        string? monitorDeviceName,
        double? customOffsetXDip,
        Func<double, double> widthProvider,
        Action<TaskbarDescriptor, double, double> onDockedGeometryChanged)
    {
        var changedMode = _isDocked != isDocked;
        _isDocked = isDocked;
        _isSuspended = false;
        _targetMonitorDeviceName = monitorDeviceName;
        _customOffsetXDip = customOffsetXDip;
        _widthProvider = widthProvider;
        _onDockedGeometryChanged = onDockedGeometryChanged;

        if (_hwnd != IntPtr.Zero)
        {
            ApplyExtendedStyles();
        }

        if (_isDocked)
        {
            if (changedMode)
            {
                InvalidateUiaCache();
            }

            if (!_reconcileTimer.IsEnabled)
            {
                _reconcileTimer.Start();
            }

            ReconcileNow(forceLayout: true);
        }
        else
        {
            _reconcileTimer.Stop();
            _eventDebounceTimer.Stop();
            ClearTaskbarOwner();
            ActiveTaskbar = null;
            if (_isHiddenByEnvironment)
            {
                _isHiddenByEnvironment = false;
                if (_window.IsLoaded && !_window.IsVisible)
                {
                    _window.Show();
                }
            }
        }
    }

    /// <summary>
    /// Immediately detaches taskbar ownership, clears WS_EX_NOACTIVATE, stops docking timers,
    /// and restores the requested floating topmost state so drag-off-taskbar can continue seamlessly.
    /// </summary>
    public void DetachForUndock(bool floatingTopmost)
    {
        _isDocked = false;
        _isSuspended = false;
        _reconcileTimer.Stop();
        _eventDebounceTimer.Stop();
        ActiveTaskbar = null;
        _isHiddenByEnvironment = false;

        if (_hwnd != IntPtr.Zero)
        {
            ClearTaskbarOwner();
            ApplyExtendedStyles();
            ApplyTopmostZOrder(floatingTopmost);
        }
    }

    /// <summary>
    /// Synchronizes the Win32 topmost Z-order band for floating mode so unchecking
    /// Always on Top reliably removes WS_EX_TOPMOST even after docked mode.
    /// </summary>
    public void ApplyTopmostZOrder(bool topmost)
    {
        if (_hwnd == IntPtr.Zero || _isDocked) return;
        _ = SetWindowPos(
            _hwnd,
            topmost ? HwndTopMost : HwndNoTopMost,
            0,
            0,
            0,
            0,
            SwpNoMove | SwpNoSize | SwpNoActivate);
    }

    /// <summary>
    /// Moves the floating window in physical pixels centered under the cursor during continuous
    /// drag-off-taskbar motion across monitors and DPI scales.
    /// </summary>
    public void MoveFloatingCenteredAtPhysicalPoint(int cursorPxX, int cursorPxY, double widthDip, double heightDip)
    {
        if (_hwnd == IntPtr.Zero) return;
        var screen = Forms.Screen.FromPoint(new System.Drawing.Point(cursorPxX, cursorPxY));
        var scale = WindowBoundsPersistence.GetDpiScaleForScreen(screen);
        var pxWidth = Math.Max(48, (int)Math.Round(widthDip * scale));
        var pxHeight = Math.Max(18, (int)Math.Round(heightDip * scale));
        var pxLeft = cursorPxX - pxWidth / 2;
        var pxTop = cursorPxY - pxHeight / 2;

        _ = SetWindowPos(_hwnd, IntPtr.Zero, pxLeft, pxTop, pxWidth, pxHeight, SwpNoZOrder | SwpNoActivate);
    }

    public void UpdateCustomPosition(string? monitorDeviceName, double? customOffsetXDip)
    {
        _targetMonitorDeviceName = monitorDeviceName;
        _customOffsetXDip = customOffsetXDip;
        if (customOffsetXDip is null)
        {
            InvalidateUiaCache();
        }
    }

    public void InvalidateUiaCache()
    {
        lock (_uiaCacheLock)
        {
            _cachedUiaTimestamp = DateTime.MinValue;
            _cachedUiaTaskbarHwnd = IntPtr.Zero;
        }
    }

    public void SuspendSync() => _isSuspended = true;

    public void ResumeSync(bool forceLayout = true)
    {
        _isSuspended = false;
        if (_isDocked)
        {
            ReconcileNow(forceLayout);
        }
    }

    public void BringWindowToForegroundForMenu()
    {
        if (_hwnd != IntPtr.Zero)
        {
            _ = SetForegroundWindow(_hwnd);
        }
    }

    public LayoutRect? GetCurrentWindowPhysicalRect()
    {
        if (_hwnd == IntPtr.Zero || !GetWindowRect(_hwnd, out var r))
        {
            return null;
        }

        return new LayoutRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    public void ReconcileNow(bool forceLayout)
    {
        if (_disposed || !_isDocked || _isSuspended || _hwnd == IntPtr.Zero)
        {
            return;
        }

        var taskbars = DiscoverTaskbars();
        var target = ResolveTargetTaskbar(taskbars, _targetMonitorDeviceName);
        if (target is null)
        {
            ActiveTaskbar = null;
            return;
        }

        ActiveTaskbar = target;

        var shouldHide = target.IsCollapsedOrHidden || IsFullscreenAppCoveringMonitor(target);
        if (shouldHide)
        {
            if (!_isHiddenByEnvironment)
            {
                _isHiddenByEnvironment = true;
                if (_window.IsVisible)
                {
                    _window.Hide();
                }
            }

            return;
        }

        if (_isHiddenByEnvironment)
        {
            _isHiddenByEnvironment = false;
            if (!_window.IsVisible)
            {
                // Show without activating so we don't steal focus from active apps.
                _ = ShowWindow(_hwnd, 4 /* SW_SHOWNOACTIVATE */);
                if (!_window.IsVisible)
                {
                    _window.Show();
                }
            }

            forceLayout = true;
        }

        var (dockTopDip, dockHeightDip) = TaskbarPlacementPolicy.ComputeVerticalFit(target.DipRect);
        var desiredWidthDip = _widthProvider?.Invoke(dockHeightDip) ?? _window.Width;
        desiredWidthDip = Math.Clamp(
            desiredWidthDip,
            WindowBoundsPersistence.MinDockedWidgetWidth,
            Math.Min(WindowBoundsPersistence.MaxDockedWidgetWidth, Math.Max(WindowBoundsPersistence.MinDockedWidgetWidth, target.DipRect.Width - 24.0)));

        double dockLeftDip;
        if (_customOffsetXDip is double customOffset)
        {
            var clamped = TaskbarPlacementPolicy.ClampHorizontalOffset(target.DipRect, customOffset, desiredWidthDip);
            dockLeftDip = target.DipRect.Left + clamped;
        }
        else
        {
            var (occupiedDip, systemTrayLeftDip) = GetOccupiedSpansDip(target);
            dockLeftDip = TaskbarPlacementPolicy.ComputeAutoHorizontalLeft(
                target.DipRect,
                occupiedDip,
                desiredWidthDip,
                systemTrayLeftDip);
        }

        var scale = target.DpiScale;
        var pxLeft = (int)Math.Round(dockLeftDip * scale);
        var pxTop = (int)Math.Round(dockTopDip * scale);
        var pxWidth = Math.Max(48, (int)Math.Round(desiredWidthDip * scale));
        var pxHeight = Math.Max(20, (int)Math.Round(dockHeightDip * scale));

        var needsPositionUpdate = forceLayout;
        if (!needsPositionUpdate && GetWindowRect(_hwnd, out var currentRect))
        {
            if (Math.Abs(currentRect.Left - pxLeft) > 1 ||
                Math.Abs(currentRect.Top - pxTop) > 1 ||
                Math.Abs((currentRect.Right - currentRect.Left) - pxWidth) > 1 ||
                Math.Abs((currentRect.Bottom - currentRect.Top) - pxHeight) > 1)
            {
                needsPositionUpdate = true;
            }
        }

        var isAboveTaskbar = IsWindowAboveTarget(_hwnd, target.Handle);
        EnsureTaskbarOwner(target.Handle);

        if (needsPositionUpdate)
        {
            if (isAboveTaskbar)
            {
                _ = SetWindowPos(
                    _hwnd,
                    IntPtr.Zero,
                    pxLeft,
                    pxTop,
                    pxWidth,
                    pxHeight,
                    SwpNoZOrder | SwpNoActivate | SwpNoSendChanging | SwpShowWindow);
            }
            else
            {
                var insertAfter = ResolveInsertAfterForTaskbar(target.Handle);
                _ = SetWindowPos(
                    _hwnd,
                    insertAfter,
                    pxLeft,
                    pxTop,
                    pxWidth,
                    pxHeight,
                    SwpNoActivate | SwpNoSendChanging | SwpShowWindow);
            }

            _onDockedGeometryChanged?.Invoke(target, desiredWidthDip, dockHeightDip);
        }
        else if (!isAboveTaskbar)
        {
            var insertAfter = ResolveInsertAfterForTaskbar(target.Handle);
            _ = SetWindowPos(
                _hwnd,
                insertAfter,
                0,
                0,
                0,
                0,
                SwpNoMove | SwpNoSize | SwpNoActivate | SwpNoSendChanging);
        }
    }

    /// <summary>
    /// Moves the docked window immediately in physical pixels during horizontal dragging.
    /// </summary>
    public void MoveDockedHorizontally(TaskbarDescriptor taskbar, double offsetFromLeftDip, double widthDip, double heightDip)
    {
        if (_hwnd == IntPtr.Zero) return;
        EnsureTaskbarOwner(taskbar.Handle);

        var clamped = TaskbarPlacementPolicy.ClampHorizontalOffset(taskbar.DipRect, offsetFromLeftDip, widthDip);
        var (dockTopDip, dockHeightDip) = TaskbarPlacementPolicy.ComputeVerticalFit(taskbar.DipRect);
        var finalHeight = heightDip > 0 ? heightDip : dockHeightDip;

        var scale = taskbar.DpiScale;
        var pxLeft = (int)Math.Round((taskbar.DipRect.Left + clamped) * scale);
        var pxTop = (int)Math.Round(dockTopDip * scale);
        var pxWidth = Math.Max(48, (int)Math.Round(widthDip * scale));
        var pxHeight = Math.Max(20, (int)Math.Round(finalHeight * scale));

        var insertAfter = ResolveInsertAfterForTaskbar(taskbar.Handle);
        _ = SetWindowPos(_hwnd, insertAfter, pxLeft, pxTop, pxWidth, pxHeight, SwpNoActivate | SwpNoSendChanging);
    }

    public static IReadOnlyList<TaskbarDescriptor> DiscoverTaskbars()
    {
        var results = new List<TaskbarDescriptor>();

        var primaryHwnd = FindWindow("Shell_TrayWnd", null);
        if (primaryHwnd != IntPtr.Zero)
        {
            var desc = BuildDescriptor(primaryHwnd, isPrimary: true);
            if (desc is not null)
            {
                results.Add(desc);
            }
        }

        var secondaryHwnd = IntPtr.Zero;
        while ((secondaryHwnd = FindWindowEx(IntPtr.Zero, secondaryHwnd, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
        {
            var desc = BuildDescriptor(secondaryHwnd, isPrimary: false);
            if (desc is not null)
            {
                results.Add(desc);
            }
        }

        return results;
    }

    public static TaskbarDescriptor? FindTaskbarContainingPhysicalPoint(int screenPxX, int screenPxY)
    {
        var taskbars = DiscoverTaskbars();
        foreach (var tb in taskbars)
        {
            if (!tb.IsHorizontal || tb.IsCollapsedOrHidden) continue;
            if (tb.PhysicalRect.ContainsPoint(screenPxX, screenPxY))
            {
                return tb;
            }
        }

        return null;
    }

    public static TaskbarDescriptor? ResolveTargetTaskbar(
        IReadOnlyList<TaskbarDescriptor> taskbars,
        string? preferredMonitorDeviceName)
    {
        var horizontal = taskbars.Where(t => t.IsHorizontal).ToList();
        if (horizontal.Count == 0)
        {
            return taskbars.FirstOrDefault();
        }

        if (!string.IsNullOrWhiteSpace(preferredMonitorDeviceName))
        {
            var exact = horizontal.FirstOrDefault(t =>
                string.Equals(t.MonitorDeviceName, preferredMonitorDeviceName, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                return exact;
            }
        }

        return horizontal.FirstOrDefault(t => t.IsPrimary) ?? horizontal[0];
    }

    private static TaskbarDescriptor? BuildDescriptor(IntPtr hwnd, bool isPrimary)
    {
        if (!GetWindowRect(hwnd, out var rect))
        {
            return null;
        }

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        var center = new System.Drawing.Point(rect.Left + width / 2, rect.Top + height / 2);
        var screen = Forms.Screen.FromPoint(center);
        var bounds = screen.Bounds;
        var dpiScale = GetDpiScaleForWindow(hwnd);

        var physicalRect = new LayoutRect(rect.Left, rect.Top, width, height);
        var dipRect = new LayoutRect(
            rect.Left / dpiScale,
            rect.Top / dpiScale,
            width / dpiScale,
            height / dpiScale);
        var monitorBounds = new LayoutRect(bounds.Left, bounds.Top, bounds.Width, bounds.Height);

        var isHorizontal = width >= height;
        var visibleW = Math.Max(0, Math.Min(rect.Right, bounds.Right) - Math.Max(rect.Left, bounds.Left));
        var visibleH = Math.Max(0, Math.Min(rect.Bottom, bounds.Bottom) - Math.Max(rect.Top, bounds.Top));
        var isCollapsed = !IsWindowVisible(hwnd) || (isHorizontal ? visibleH <= 6 : visibleW <= 6);

        return new TaskbarDescriptor(
            Handle: hwnd,
            MonitorDeviceName: screen.DeviceName,
            IsPrimary: isPrimary || screen.Primary,
            DpiScale: dpiScale,
            PhysicalRect: physicalRect,
            DipRect: dipRect,
            MonitorPhysicalBounds: monitorBounds,
            IsHorizontal: isHorizontal,
            IsCollapsedOrHidden: isCollapsed);
    }

    private (IReadOnlyList<LayoutRect> OccupiedDip, double? SystemTrayLeftDip) GetOccupiedSpansDip(TaskbarDescriptor taskbar)
    {
        var now = DateTime.UtcNow;
        IReadOnlyList<LayoutRect> cachedOccupied;
        double? cachedTrayLeft;
        bool isFresh;
        bool hasCacheForHandle;

        lock (_uiaCacheLock)
        {
            hasCacheForHandle = _cachedUiaTaskbarHwnd == taskbar.Handle;
            isFresh = hasCacheForHandle && (now - _cachedUiaTimestamp).TotalSeconds < 2.5;
            cachedOccupied = _cachedOccupiedDip;
            cachedTrayLeft = _cachedSystemTrayLeftDip;
        }

        if (isFresh)
        {
            return (cachedOccupied, cachedTrayLeft);
        }

        TriggerBackgroundUiaProbe(taskbar);

        if (hasCacheForHandle)
        {
            return (cachedOccupied, cachedTrayLeft);
        }

        // Fast, non-blocking Win32 child probe for immediate first placement while UIA scans off-thread.
        return ProbeWin32TaskbarChildren(taskbar);
    }

    private void TriggerBackgroundUiaProbe(TaskbarDescriptor taskbar)
    {
        if (_disposed || Interlocked.CompareExchange(ref _uiaProbeRunning, 1, 0) != 0)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                if (_disposed) return;

                var (occupied, systemTrayLeftDip) = ProbeWin32TaskbarChildren(taskbar);
                var mutable = occupied is List<LayoutRect> list ? list : occupied.ToList();
                var scale = taskbar.DpiScale;

                try
                {
                    var root = AutomationElement.FromHandle(taskbar.Handle);
                    if (root is not null)
                    {
                        var condition = new OrCondition(
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox));

                        var elements = root.FindAll(TreeScope.Descendants, condition);
                        var maxInspect = Math.Min(elements.Count, 80);
                        for (var i = 0; i < maxInspect; i++)
                        {
                            if (_disposed) return;
                            try
                            {
                                var el = elements[i];
                                var r = el.Current.BoundingRectangle;
                                if (r.IsEmpty || double.IsInfinity(r.Left) || double.IsNaN(r.Left) || r.Width <= 1 || r.Height <= 1)
                                {
                                    continue;
                                }

                                var dip = new LayoutRect(r.Left / scale, r.Top / scale, r.Width / scale, r.Height / scale);
                                if (dip.Width >= taskbar.DipRect.Width * 0.80) continue;
                                if (!dip.Intersects(taskbar.DipRect)) continue;

                                mutable.Add(dip);

                                // On Windows 11 where TrayNotifyWnd may be narrower than the XAML tray chevron/quick settings,
                                // pull systemTrayLeftDip left to include rightmost system tray buttons if they sit near the right edge.
                                if (taskbar.IsPrimary &&
                                    dip.Left > taskbar.DipRect.Left + taskbar.DipRect.Width * 0.65 &&
                                    systemTrayLeftDip is double currentTrayLeft &&
                                    dip.Right >= currentTrayLeft - 6.0 &&
                                    dip.Left < currentTrayLeft &&
                                    (currentTrayLeft - dip.Left) < 90.0)
                                {
                                    systemTrayLeftDip = dip.Left;
                                }
                            }
                            catch
                            {
                            }
                        }
                    }
                }
                catch
                {
                    // UIA can fail transiently during explorer transitions; Win32 child bounds still work cleanly.
                }

                lock (_uiaCacheLock)
                {
                    _cachedUiaTaskbarHwnd = taskbar.Handle;
                    _cachedUiaTimestamp = DateTime.UtcNow;
                    _cachedOccupiedDip = mutable;
                    _cachedSystemTrayLeftDip = systemTrayLeftDip;
                }

                if (!_disposed && _isDocked && !_isSuspended && _customOffsetXDip is null)
                {
                    _window.Dispatcher.BeginInvoke(() => ReconcileNow(forceLayout: false));
                }
            }
            finally
            {
                Interlocked.Exchange(ref _uiaProbeRunning, 0);
            }
        });
    }

    private static (List<LayoutRect> OccupiedDip, double? SystemTrayLeftDip) ProbeWin32TaskbarChildren(TaskbarDescriptor taskbar)
    {
        var occupied = new List<LayoutRect>();
        double? systemTrayLeftDip = null;
        var scale = taskbar.DpiScale;

        // Fast, reliable Win32 child probe for the System Tray (primary taskbar).
        var trayNotifyHwnd = FindWindowEx(taskbar.Handle, IntPtr.Zero, "TrayNotifyWnd", null);
        if (trayNotifyHwnd != IntPtr.Zero && GetWindowRect(trayNotifyHwnd, out var trayRect))
        {
            var trayDip = new LayoutRect(
                trayRect.Left / scale,
                trayRect.Top / scale,
                (trayRect.Right - trayRect.Left) / scale,
                (trayRect.Bottom - trayRect.Top) / scale);
            if (!trayDip.IsEmpty)
            {
                occupied.Add(trayDip);
                systemTrayLeftDip = trayDip.Left;
            }
        }

        // Also check classic Start button / TrayButton children if present.
        foreach (var childClass in new[] { "Start", "TrayButton" })
        {
            var child = IntPtr.Zero;
            while ((child = FindWindowEx(taskbar.Handle, child, childClass, null)) != IntPtr.Zero)
            {
                if (IsWindowVisible(child) && GetWindowRect(child, out var cr))
                {
                    var dip = new LayoutRect(cr.Left / scale, cr.Top / scale, (cr.Right - cr.Left) / scale, (cr.Bottom - cr.Top) / scale);
                    if (!dip.IsEmpty && dip.Width < taskbar.DipRect.Width * 0.5)
                    {
                        occupied.Add(dip);
                    }
                }
            }
        }

        return (occupied, systemTrayLeftDip);
    }

    private bool IsFullscreenAppCoveringMonitor(TaskbarDescriptor taskbar)
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == _hwnd || fg == taskbar.Handle)
        {
            return false;
        }

        _ = GetWindowThreadProcessId(fg, out var fgPid);
        if (fgPid == _ownProcessId)
        {
            return false;
        }

        if (!IsWindowVisible(fg) || IsIconic(fg))
        {
            return false;
        }

        var className = GetWindowClassName(fg);
        if (IsShellWindowClass(className))
        {
            return false;
        }

        if (IsShellProcessId(fgPid))
        {
            return false;
        }

        if (!TryGetWindowBounds(fg, out var fgRect))
        {
            return false;
        }

        var mon = taskbar.MonitorPhysicalBounds;
        const int tolerance = 2;
        return fgRect.Left <= mon.Left + tolerance &&
               fgRect.Top <= mon.Top + tolerance &&
               fgRect.Right >= mon.Right - tolerance &&
               fgRect.Bottom >= mon.Bottom - tolerance;
    }

    public static bool IsShellWindowClass(string className) =>
        className is
            "Progman" or
            "WorkerW" or
            "Shell_TrayWnd" or
            "Shell_SecondaryTrayWnd" or
            "Windows.UI.Core.CoreWindow" or
            "XamlExplorerHostIslandWindow" or
            "TopLevelWindowForOverflowXamlIsland" or
            "Shell_InputSwitchTopLevelWindow" or
            "ControlCenterWindow" or
            "NotifyIconOverflowWindow" or
            "Xaml_WindowedPopupClass" or
            "PopupHost" or
            "TaskListThumbnailWnd" or
            "MultitaskingViewFrame" or
            "ForegroundStaging" or
            "#32768";

    public static bool IsShellProcessName(string? processName) =>
        !string.IsNullOrEmpty(processName) &&
        (string.Equals(processName, "explorer", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(processName, "ShellExperienceHost", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(processName, "StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(processName, "SearchHost", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(processName, "SearchApp", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(processName, "TextInputHost", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(processName, "ShellHost", StringComparison.OrdinalIgnoreCase));

    private static bool IsShellProcessId(uint pid)
    {
        if (pid == 0) return false;
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            return IsShellProcessName(proc.ProcessName);
        }
        catch
        {
            return false;
        }
    }

    private void EnsureTaskbarOwner(IntPtr taskbarHwnd)
    {
        if (_hwnd == IntPtr.Zero || taskbarHwnd == IntPtr.Zero) return;
        var currentOwner = GetWindowLongPtr(_hwnd, GwlpHwndParent);
        if (currentOwner != taskbarHwnd)
        {
            _ = SetWindowLongPtr(_hwnd, GwlpHwndParent, taskbarHwnd);
        }

        _ownedTaskbarHwnd = taskbarHwnd;
    }

    private void ClearTaskbarOwner()
    {
        if (_hwnd != IntPtr.Zero && (_ownedTaskbarHwnd != IntPtr.Zero || GetWindowLongPtr(_hwnd, GwlpHwndParent) != IntPtr.Zero))
        {
            _ = SetWindowLongPtr(_hwnd, GwlpHwndParent, IntPtr.Zero);
        }

        _ownedTaskbarHwnd = IntPtr.Zero;
    }

    private IntPtr ResolveInsertAfterForTaskbar(IntPtr taskbarHwnd)
    {
        // Place _hwnd immediately above taskbarHwnd without climbing above any open
        // taskbar right-click menu, Jump List, or Start Menu already above the taskbar.
        var prev = GetWindow(taskbarHwnd, GwHwndPrev);
        if (prev == _hwnd)
        {
            prev = GetWindow(_hwnd, GwHwndPrev);
        }

        return prev == IntPtr.Zero ? HwndTopMost : prev;
    }

    private static bool TryGetWindowBounds(IntPtr hwnd, out NativeRect rect)
    {
        if (DwmGetWindowAttribute(hwnd, DwmwaExtendedFrameBounds, out rect, Marshal.SizeOf<NativeRect>()) == 0 &&
            rect.Right > rect.Left && rect.Bottom > rect.Top)
        {
            return true;
        }

        return GetWindowRect(hwnd, out rect);
    }

    private static bool IsWindowAboveTarget(IntPtr windowHwnd, IntPtr targetHwnd)
    {
        // Walk upward (GW_HWNDPREV) from targetHwnd; if we encounter windowHwnd, it is above targetHwnd.
        var current = GetWindow(targetHwnd, GwHwndPrev);
        for (var steps = 0; steps < 200 && current != IntPtr.Zero; steps++)
        {
            if (current == windowHwnd)
            {
                return true;
            }

            current = GetWindow(current, GwHwndPrev);
        }

        return false;
    }

    private void ApplyExtendedStyles()
    {
        if (_hwnd == IntPtr.Zero) return;
        var exStyle = GetWindowLong(_hwnd, GwlExStyle);
        var desired = exStyle | WsExToolWindow;
        desired = _isDocked ? (desired | WsExNoActivate) : (desired & ~WsExNoActivate);
        if (desired != exStyle)
        {
            _ = SetWindowLong(_hwnd, GwlExStyle, desired);
        }
    }

    private void InstallWinEventHooks()
    {
        if (_winEventProc is not null) return;
        _winEventProc = OnWinEvent;
        _foregroundHook = SetWinEventHook(
            EventSystemForeground,
            EventSystemForeground,
            IntPtr.Zero,
            _winEventProc,
            0,
            0,
            WineventOutOfContext | WineventSkipOwnProcess);

        _locationHook = SetWinEventHook(
            EventObjectLocationChange,
            EventObjectLocationChange,
            IntPtr.Zero,
            _winEventProc,
            0,
            0,
            WineventOutOfContext | WineventSkipOwnProcess);
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_disposed || !_isDocked || _isSuspended) return;

        // Filter location-change noise: only react to top-level window moves of the active taskbar.
        if (eventType == EventObjectLocationChange)
        {
            if (idObject != 0 || ActiveTaskbar is null || hwnd != ActiveTaskbar.Handle)
            {
                return;
            }

            InvalidateUiaCache();
        }

        _window.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed || !_isDocked || _isSuspended) return;
            if (!_eventDebounceTimer.IsEnabled)
            {
                _eventDebounceTimer.Start();
            }
        });
    }

    private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreatedMessage != 0 && (uint)msg == _taskbarCreatedMessage)
        {
            InvalidateUiaCache();
            if (_isDocked)
            {
                _window.Dispatcher.BeginInvoke(() => ReconcileNow(forceLayout: true));
            }
        }

        return IntPtr.Zero;
    }

    public static double GetDpiScaleForWindow(IntPtr hwnd)
    {
        try
        {
            var dpi = GetDpiForWindow(hwnd);
            if (dpi >= 96)
            {
                return dpi / 96.0;
            }
        }
        catch
        {
        }

        return 1.0;
    }

    private static string GetWindowClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        var len = GetClassName(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString() : string.Empty;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _reconcileTimer.Stop();
        _eventDebounceTimer.Stop();
        ClearTaskbarOwner();

        if (_foregroundHook != IntPtr.Zero)
        {
            _ = UnhookWinEvent(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
        }

        if (_locationHook != IntPtr.Zero)
        {
            _ = UnhookWinEvent(_locationHook);
            _locationHook = IntPtr.Zero;
        }

        _hwndSource?.RemoveHook(WndProcHook);
        _hwndSource = null;
        _winEventProc = null;
    }

    // MARK: - Win32 P/Invoke

    private delegate void WinEventDelegate(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr hWndParent, IntPtr hWndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect lpRect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out NativeRect pvAttribute, int cbAttribute);

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private static int GetWindowLong(IntPtr hWnd, int nIndex) =>
        IntPtr.Size == 8 ? (int)GetWindowLongPtr64(hWnd, nIndex) : GetWindowLong32(hWnd, nIndex);

    private static int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong) =>
        IntPtr.Size == 8 ? (int)SetWindowLongPtr64(hWnd, nIndex, new IntPtr(dwNewLong)) : SetWindowLong32(hWnd, nIndex, dwNewLong);

    private static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : new IntPtr(GetWindowLong32(hWnd, nIndex));

    private static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong) =>
        IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong) : new IntPtr(SetWindowLong32(hWnd, nIndex, dwNewLong.ToInt32()));
}
