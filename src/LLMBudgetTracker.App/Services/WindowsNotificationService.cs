using LLMBudgetTracker.Core.Services;
using Forms = System.Windows.Forms;

namespace LLMBudgetTracker.App.Services;

/// <summary>
/// Displays native Windows 10/11 Action Center toast notifications using the active
/// NotifyIcon balloon API (no extra WinRT TFM or package dependencies required).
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
        if (icon is null || !icon.Visible)
        {
            return;
        }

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
}
