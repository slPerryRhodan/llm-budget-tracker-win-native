using System.Windows;
using System.Windows.Threading;
using LLMBudgetTracker.App.Services;
using LLMBudgetTracker.Core.Services;
using LLMBudgetTracker.Core.ViewModels;

namespace LLMBudgetTracker.App;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Local\LLMBudgetTracker_SingleInstance";

    private Mutex? _instanceMutex;
    private JsonSettingsStore? _settingsStore;
    private WindowsNetworkMonitor? _networkMonitor;
    private BudgetViewModel? _budgetViewModel;
    private AntigravityViewModel? _antigravityViewModel;
    private UpdateViewModel? _updateViewModel;
    private WindowsUpdateInstaller? _updateInstaller;
    private TrayController? _trayController;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        var isRelaunch = e.Args.Any(a => string.Equals(a, "--relaunch", StringComparison.OrdinalIgnoreCase));
        if (!TryAcquireSingleInstanceMutex(waitForPrevious: isRelaunch))
        {
            Shutdown();
            return;
        }

        _settingsStore = new JsonSettingsStore();
        var settingsStore = _settingsStore;
        var secretStore = new CredentialManagerStore();
        var encryptedStore = new AesGcmEncryptedStore();
        var autoStart = new RegistryAutoStartService();
        var clipboard = new WindowsClipboardService();
        var notificationService = new WindowsNotificationService();
        var antigravityCli = new AntigravityCliService();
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
            lifecycle: lifecycle,
            startTimerImmediately: false);

        _antigravityViewModel = new AntigravityViewModel(
            settings: settingsStore,
            encryptedStore: encryptedStore,
            cli: antigravityCli,
            devMode: _budgetViewModel.DevMode,
            requestLogger: _budgetViewModel.RequestLogger,
            notifications: notificationService);

        _budgetViewModel.AttachSecondaryRefresh(ct => _antigravityViewModel.RefreshAsync(ct));

        _updateInstaller = new WindowsUpdateInstaller(lifecycle);
        _updateViewModel = new UpdateViewModel(
            settings: settingsStore,
            checker: new UpdateChecker(),
            currentVersion: UpdateChecker.AppVersion,
            networkMonitor: _networkMonitor,
            installer: _updateInstaller);

        _trayController = new TrayController(
            _budgetViewModel,
            _antigravityViewModel,
            _updateViewModel,
            settingsStore,
            secretStore,
            autoStart,
            clipboard,
            lifecycle,
            notificationService);

        _budgetViewModel.StartTimer();
        _updateViewModel.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;

        _trayController?.Dispose();
        _updateViewModel?.Dispose();
        _updateInstaller?.Dispose();
        _antigravityViewModel?.Dispose();
        _budgetViewModel?.Dispose();
        _networkMonitor?.Dispose();
        _settingsStore?.Dispose();
        ReleaseSingleInstanceMutex();
        base.OnExit(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e) =>
        CrashLogger.Log("DispatcherUnhandledException", e.Exception);

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e) =>
        CrashLogger.Log("AppDomain.UnhandledException", e.ExceptionObject as Exception);

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        CrashLogger.Log("TaskScheduler.UnobservedTaskException", e.Exception);
        e.SetObserved();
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
