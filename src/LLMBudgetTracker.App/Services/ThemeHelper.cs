using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace LLMBudgetTracker.App.Services;

/// <summary>
/// Resolves whether the WPF application is currently rendering in Windows Dark or Light theme.
/// </summary>
public static class ThemeHelper
{
    public static bool IsDarkAppTheme(FrameworkElement? element = null)
    {
        var resource = element?.TryFindResource("SolidBackgroundFillColorBaseBrush")
                       ?? System.Windows.Application.Current?.TryFindResource("SolidBackgroundFillColorBaseBrush");
        if (resource is SolidColorBrush brush)
        {
            var c = brush.Color;
            var luminance = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
            return luminance < 0.5;
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                writable: false);
            var val = key?.GetValue("AppsUseLightTheme");
            return val is int intVal && intVal == 0;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>
    /// Resolves whether the Windows taskbar itself is rendering in Dark theme
    /// (controlled separately from app theme via SystemUsesLightTheme).
    /// </summary>
    public static bool IsDarkTaskbarTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                writable: false);
            var val = key?.GetValue("SystemUsesLightTheme");
            return !(val is int intVal && intVal != 0);
        }
        catch
        {
            return true;
        }
    }
}
