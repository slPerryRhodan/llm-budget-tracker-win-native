using System.Diagnostics;
using LLMBudgetTracker.Core.Services;

namespace LLMBudgetTracker.App.Services;

public sealed class WindowsClipboardService : IClipboardService
{
    public void SetText(string text)
    {
        var app = System.Windows.Application.Current;
        if (app?.Dispatcher is not null && !app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.Invoke(() => System.Windows.Clipboard.SetText(text));
        }
        else
        {
            System.Windows.Clipboard.SetText(text);
        }
    }
}

public sealed class WindowsAppLifecycleService : IAppLifecycleService
{
    private readonly Action _beforeRelaunch;

    public WindowsAppLifecycleService(Action beforeRelaunch)
    {
        _beforeRelaunch = beforeRelaunch;
    }

    public void Relaunch()
    {
        _beforeRelaunch();
        var exePath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exePath))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = "--relaunch",
                UseShellExecute = true
            });
        }

        Shutdown();
    }

    public void Shutdown()
    {
        var app = System.Windows.Application.Current;
        if (app is null) return;
        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(() => app.Shutdown());
        }
        else
        {
            app.Shutdown();
        }
    }
}
