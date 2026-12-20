using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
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
        var dpi = VisualTreeHelper.GetDpi(this);
        var scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        var scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        var screenLeft = screen.Bounds.Left / scaleX;
        var screenTop = screen.Bounds.Top / scaleY;
        var screenRight = screen.Bounds.Right / scaleX;
        var screenBottom = screen.Bounds.Bottom / scaleY;
        var workBottom = screen.WorkingArea.Bottom / scaleY;
        var workTop = screen.WorkingArea.Top / scaleY;

        var cursorX = anchorScreenPt.X / scaleX;
        var cursorY = anchorScreenPt.Y / scaleY;

        var width = ActualWidth > 0 ? ActualWidth : 220;
        var height = ActualHeight > 0 ? ActualHeight : 120;

        const double edgeMargin = 6;
        const double cursorOffset = 18;

        var left = Math.Clamp(
            cursorX - width / 2.0,
            screenLeft + edgeMargin,
            Math.Max(screenLeft + edgeMargin, screenRight - width - edgeMargin));

        // Prefer placing above the taskbar or hovered icon; flip below if near the top edge.
        double top;
        if (cursorY >= workBottom - 4)
        {
            // Cursor is on a bottom taskbar
            top = workBottom - height - 4;
        }
        else if (cursorY <= workTop + 4 && workTop > screenTop + 10)
        {
            // Cursor is on a top taskbar
            top = workTop + 4;
        }
        else
        {
            // Cursor is inside the overflow flyout or vertical taskbar
            top = cursorY - height - cursorOffset;
            if (top < screenTop + edgeMargin)
            {
                top = Math.Min(screenBottom - height - edgeMargin, cursorY + cursorOffset);
            }
        }

        Left = left;
        Top = Math.Clamp(top, screenTop + edgeMargin, Math.Max(screenTop + edgeMargin, screenBottom - height - edgeMargin));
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
