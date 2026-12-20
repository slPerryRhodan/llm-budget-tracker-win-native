using LLMBudgetTracker.Core.Services;
using Microsoft.Win32;

namespace LLMBudgetTracker.App.Services;

/// <summary>
/// Per-user Launch at Login via HKCU\Software\Microsoft\Windows\CurrentVersion\Run.
/// Requires no administrator privileges.
/// </summary>
public sealed class RegistryAutoStartService : IAutoStartService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "LLMBudgetTracker";

    public bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
                var existing = key?.GetValue(ValueName) as string;
                return !string.IsNullOrWhiteSpace(existing);
            }
            catch
            {
                return false;
            }
        }
    }

    public void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath);

        if (enabled)
        {
            var exePath = Environment.ProcessPath
                ?? throw new InvalidOperationException("Unable to determine current executable path.");
            key.SetValue(ValueName, $"\"{exePath}\"", RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
