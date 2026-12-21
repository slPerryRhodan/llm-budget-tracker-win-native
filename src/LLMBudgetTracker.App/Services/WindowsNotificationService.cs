using System.Drawing;
using System.Windows.Threading;
using LLMBudgetTracker.Core.Services;
using Forms = System.Windows.Forms;

namespace LLMBudgetTracker.App.Services;

/// <summary>
/// Displays native Windows 10/11 Action Center toast notifications using the active
/// NotifyIcon balloon API (or a short-lived transient NotifyIcon when system tray icons are hidden).
/// </summary>
public sealed class WindowsNotificationService : INotificationService
{
    private Func<Forms.NotifyIcon?>? _iconProvider;

    public void AttachIconProvider(Func<Forms.NotifyIcon?> iconProvider)
    {
        _iconProvider = iconProvider;
    }

    public void Show(string title, string message, bool isWarning = false)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => ShowCore(title, message, isWarning));
            return;
        }

        ShowCore(title, message, isWarning);
    }

    private void ShowCore(string title, string message, bool isWarning)
    {
        var icon = _iconProvider?.Invoke();
        if (icon is not null && icon.Visible)
        {
            TryShowBalloon(icon, title, message, isWarning);
            return;
        }

        // System tray icons are hidden: spawn a short-lived NotifyIcon solely to dispatch the toast.
        try
        {
            var transient = new Forms.NotifyIcon
            {
                Icon = LoadAppIcon(),
                Text = "LLM Budget Tracker",
                Visible = true
            };

            TryShowBalloon(transient, title, message, isWarning);

            var cleanup = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            cleanup.Tick += (_, _) =>
            {
                cleanup.Stop();
                try
                {
                    transient.Visible = false;
                    transient.Dispose();
                }
                catch
                {
                }
            };
            cleanup.Start();
        }
        catch
        {
        }
    }

    private static void TryShowBalloon(Forms.NotifyIcon icon, string title, string message, bool isWarning)
    {
        try
        {
            icon.ShowBalloonTip(
                timeout: 6000,
                tipTitle: title,
                tipText: message,
                tipIcon: isWarning ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
        }
        catch
        {
        }
    }

    private static Icon LoadAppIcon()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath))
            {
                var extracted = Icon.ExtractAssociatedIcon(exePath);
                if (extracted is not null)
                {
                    return extracted;
                }
            }
        }
        catch
        {
        }

        return SystemIcons.Application;
    }
}
