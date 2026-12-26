using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using LLMBudgetTracker.App.Services;
using LLMBudgetTracker.Core.Models;
using Forms = System.Windows.Forms;

namespace LLMBudgetTracker.App.Views;

/// <summary>
/// Non-activating Fluent hover tooltip popup for the Windows System Tray icon,
/// bypassing Windows NotifyIcon.Text's 127-character limit so the tray icon shows
/// the exact same full details as the floating progress bar widget.
/// </summary>
public partial class TrayTooltipWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    public TrayTooltipWindow()
    {
        InitializeComponent();
        SourceInitialized += OnSourceInitialized;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        var exStyle = GetWindowLong(hwnd, GwlExStyle);
        _ = SetWindowLong(hwnd, GwlExStyle, exStyle | WsExNoActivate | WsExToolWindow | WsExTransparent);
    }

    public void UpdateContent(string title, string body)
    {
        TitleText.Text = title;
        BodyText.Text = body;
    }

    public void ShowNearScreenPoint(System.Drawing.Point anchorScreenPt)
    {
        var wasVisible = IsVisible;
        if (!wasVisible)
        {
            Opacity = 0;
            PositionAtScreenPoint(anchorScreenPt);
            Show();
        }

        UpdateLayout();
        PositionAtScreenPoint(anchorScreenPt);

        if (!wasVisible)
        {
            Opacity = 1;
        }
    }

    private void PositionAtScreenPoint(System.Drawing.Point anchorScreenPt)
    {
        var screen = Forms.Screen.FromPoint(anchorScreenPt);
        var scale = WindowBoundsPersistence.GetDpiScaleForScreen(screen);

        var widthDip = ActualWidth > 0 ? ActualWidth : 220;
        var heightDip = ActualHeight > 0 ? ActualHeight : 120;
        var widthPx = Math.Max(1, (int)Math.Round(widthDip * scale));
        var heightPx = Math.Max(1, (int)Math.Round(heightDip * scale));
        var edgeMarginPx = (int)Math.Round(6.0 * scale);
        var cursorOffsetPx = (int)Math.Round(18.0 * scale);

        var bounds = new LayoutRect(screen.Bounds.Left, screen.Bounds.Top, screen.Bounds.Width, screen.Bounds.Height);
        var work = new LayoutRect(screen.WorkingArea.Left, screen.WorkingArea.Top, screen.WorkingArea.Width, screen.WorkingArea.Height);

        var (leftPx, topPx) = ScreenPlacementMath.ComputeTooltipPhysicalOrigin(
            cursorPxX: anchorScreenPt.X,
            cursorPxY: anchorScreenPt.Y,
            screenPhysicalBounds: bounds,
            screenPhysicalWorkArea: work,
            tooltipPxWidth: widthPx,
            tooltipPxHeight: heightPx,
            edgeMarginPx: edgeMarginPx,
            cursorOffsetPx: cursorOffsetPx);

        WindowBoundsPersistence.MoveWindowPhysical(this, leftPx, topPx, scale);
    }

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
}
