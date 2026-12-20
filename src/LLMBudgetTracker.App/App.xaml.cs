using System.Windows;
using LLMBudgetTracker.App.Services;
using LLMBudgetTracker.Core.Services;
using LLMBudgetTracker.Core.ViewModels;

namespace LLMBudgetTracker.App;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Local\LLMBudgetTracker_SingleInstance";

    private Mutex? _instanceMutex;
    private WindowsNetworkMonitor? _networkMonitor;
    private BudgetViewModel? _budgetViewModel;
    private UpdateViewModel? _updateViewModel;
    private TrayController? _trayController;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var isRelaunch = e.Args.Any(a => string.Equals(a, "--relaunch", StringComparison.OrdinalIgnoreCase));
        if (!TryAcquireSingleInstanceMutex(waitForPrevious: isRelaunch))
        {
            Shutdown();
            return;
        }

        var settingsStore = new JsonSettingsStore();
        var secretStore = new CredentialManagerStore();
        var encryptedStore = new AesGcmEncryptedStore();
        var autoStart = new RegistryAutoStartService();
        var clipboard = new WindowsClipboardService();
        _networkMonitor = new WindowsNetworkMonitor();

        var lifecycle = new WindowsAppLifecycleService(() =>
        {
            try
            {
                autoStart.SetEnabled(false);
            }
            catch
            {
            }

            encryptedStore.ClearAllAndDeleteKey();
            ReleaseSingleInstanceMutex();
        });

        _budgetViewModel = new BudgetViewModel(
            settings: settingsStore,
            secrets: secretStore,
            encryptedStore: encryptedStore,
            networkMonitor: _networkMonitor,
            lifecycle: lifecycle);

        _updateViewModel = new UpdateViewModel(
            settings: settingsStore,
            checker: new UpdateChecker(),
            currentVersion: UpdateChecker.AppVersion,
            networkMonitor: _networkMonitor,
            clipboard: clipboard);

        _trayController = new TrayController(
            _budgetViewModel,
            _updateViewModel,
            settingsStore,
            secretStore,
            autoStart,
            clipboard,
            lifecycle);

        _updateViewModel.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _trayController?.Dispose();
        _updateViewModel?.Dispose();
        _budgetViewModel?.Dispose();
        _networkMonitor?.Dispose();
        ReleaseSingleInstanceMutex();
        base.OnExit(e);
    }

    private bool TryAcquireSingleInstanceMutex(bool waitForPrevious)
    {
        _instanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var createdNew);
        if (createdNew)
        {
            return true;
        }

        if (waitForPrevious)
        {
            try
            {
                if (_instanceMutex.WaitOne(TimeSpan.FromSeconds(5)))
                {
                    return true;
                }
            }
            catch (AbandonedMutexException)
            {
                return true;
            }
        }

        _instanceMutex.Dispose();
        _instanceMutex = null;
        return false;
    }

    private void ReleaseSingleInstanceMutex()
    {
        if (_instanceMutex is null) return;
        try
        {
            _instanceMutex.ReleaseMutex();
        }
        catch
        {
        }

        _instanceMutex.Dispose();
        _instanceMutex = null;
    }
}
