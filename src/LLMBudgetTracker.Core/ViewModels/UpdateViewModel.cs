using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;

namespace LLMBudgetTracker.Core.ViewModels;

public sealed class UpdateViewModel : ObservableObject, IDisposable
{
    public const string DefaultReleasesPageUrl =
        "https://github.com/slPerryRhodan/llm-budget-tracker-win-native/releases/latest";

    public static readonly TimeSpan ReachabilityRetryInterval = TimeSpan.FromHours(1);

    private readonly ISettingsStore _settings;
    private readonly IUpdateChecking _checker;
    private readonly IUpdateInstaller? _installer;
    private readonly INetworkMonitor? _networkMonitor;
    private readonly string _currentVersion;
    private readonly Func<DateTimeOffset> _now;

    private AvailableUpdate? _availableUpdate;
    private bool _enabled;
    private bool _isChecking;
    private bool _isInstalling;
    private double? _installProgress;
    private string? _statusMessage;
    private bool _isStatusError;
    private readonly SemaphoreSlim _checkGate = new(1, 1);
    private readonly SemaphoreSlim _installGate = new(1, 1);
    private readonly object _scheduleLock = new();
    private CancellationTokenSource? _scheduleCts;
    private DateTimeOffset? _lastReachabilityRetry;
    private bool _hasStarted;
    private bool _disposed;

    public UpdateViewModel(
        ISettingsStore settings,
        IUpdateChecking? checker = null,
        string? currentVersion = null,
        INetworkMonitor? networkMonitor = null,
        IClipboardService? clipboard = null,
        Func<DateTimeOffset>? now = null,
        IUpdateInstaller? installer = null)
    {
        _ = clipboard;
        _settings = settings;
        _checker = checker ?? new UpdateChecker();
        _installer = installer;
        _currentVersion = currentVersion ?? UpdateChecker.AppVersion;
        _networkMonitor = networkMonitor;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _enabled = _settings.GetBool(StorageKeys.Update.CheckEnabled) ?? true;
    }

    public string CurrentVersion => _currentVersion;

    public AvailableUpdate? AvailableUpdate
    {
        get => _availableUpdate;
        private set => SetProperty(ref _availableUpdate, value);
    }

    public bool IsEnabled
    {
        get => _enabled;
        set => SetEnabled(value);
    }

    public bool IsChecking
    {
        get => _isChecking;
        private set => SetProperty(ref _isChecking, value);
    }

    public bool IsInstalling
    {
        get => _isInstalling;
        private set => SetProperty(ref _isInstalling, value);
    }

    public double? InstallProgress
    {
        get => _installProgress;
        private set => SetProperty(ref _installProgress, value);
    }

    public string? StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool IsStatusError
    {
        get => _isStatusError;
        private set => SetProperty(ref _isStatusError, value);
    }

    public void Start()
    {
        if (_hasStarted) return;
        _hasStarted = true;
        if (_networkMonitor is not null)
        {
            _networkMonitor.BecameReachable += HandleBecameReachable;
        }

        Reevaluate();
        if (_enabled)
        {
            StartSchedule(checkImmediatelyOnStart: true);
        }
    }

    public void Dismiss()
    {
        if (AvailableUpdate is null || IsInstalling) return;
        _settings.SetString(StorageKeys.Update.DismissedVersion, AvailableUpdate.Version);
        Reevaluate();
    }

    public void Reevaluate(DateTimeOffset? now = null)
    {
        var reference = now ?? _now();
        AvailableUpdate? update = null;
        if (_enabled)
        {
            update = UpdatePolicy.AvailableUpdate(
                currentVersion: _currentVersion,
                release: StoredRelease,
                dismissedVersion: _settings.GetString(StorageKeys.Update.DismissedVersion),
                now: reference);
        }

        if (!Equals(update, _availableUpdate))
        {
            AvailableUpdate = update;
        }
    }

    public async Task CheckIfDueAsync(DateTimeOffset? now = null, CancellationToken cancellationToken = default)
    {
        if (!_enabled) return;
        var reference = now ?? _now();
        Reevaluate(reference);
        if (!UpdatePolicy.IsCheckDue(LastCheck, reference))
        {
            return;
        }

        await PerformCheckAsync(reference, isManual: false, cancellationToken).ConfigureAwait(false);
    }

    public async Task CheckNowAsync(CancellationToken cancellationToken = default)
    {
        await PerformCheckAsync(_now(), isManual: true, cancellationToken).ConfigureAwait(false);
    }

    public async Task<UpdateInstallResult> InstallUpdateAsync(CancellationToken cancellationToken = default)
    {
        var update = AvailableUpdate;
        if (update is null)
        {
            return new UpdateInstallResult(UpdateInstallOutcome.Failed, "No update is currently available.");
        }

        if (!_installGate.Wait(0))
        {
            return new UpdateInstallResult(UpdateInstallOutcome.Failed, "An update is already in progress.");
        }

        if (_installer is null)
        {
            _installGate.Release();
            var err = "Automatic installer is not available on this platform.";
            IsStatusError = true;
            StatusMessage = err;
            return new UpdateInstallResult(UpdateInstallOutcome.Failed, err);
        }

        IsInstalling = true;
        IsStatusError = false;
        InstallProgress = null;
        StatusMessage = $"Preparing v{update.Version}…";

        try
        {
            var result = await _installer.InstallUpdateAsync(
                update,
                reportProgress: (fraction, stage) =>
                {
                    InstallProgress = fraction;
                    StatusMessage = fraction is double p
                        ? $"{stage} ({Math.Round(p * 100.0).ToString("F0", CultureInfo.InvariantCulture)}%)"
                        : stage;
                },
                cancellationToken: cancellationToken).ConfigureAwait(false);

            IsStatusError = result.Outcome == UpdateInstallOutcome.Failed;
            StatusMessage = result.Message;
            return result;
        }
        catch (OperationCanceledException)
        {
            IsStatusError = false;
            StatusMessage = "Update cancelled.";
            return new UpdateInstallResult(UpdateInstallOutcome.Failed, "Update cancelled.");
        }
        catch (Exception ex)
        {
            IsStatusError = true;
            StatusMessage = ex.Message;
            return new UpdateInstallResult(UpdateInstallOutcome.Failed, ex.Message);
        }
        finally
        {
            IsInstalling = false;
            InstallProgress = null;
            _installGate.Release();
        }
    }

    private void SetEnabled(bool newValue)
    {
        if (newValue == _enabled) return;
        _enabled = newValue;
        OnPropertyChanged(nameof(IsEnabled));
        _settings.SetBool(StorageKeys.Update.CheckEnabled, newValue);

        if (newValue)
        {
            if (_hasStarted)
            {
                StartSchedule(checkImmediatelyOnStart: false);
            }
        }
        else
        {
            lock (_scheduleLock)
            {
                _scheduleCts?.Cancel();
                _scheduleCts = null;
            }
        }

        Reevaluate();
    }

    private void StartSchedule(bool checkImmediatelyOnStart)
    {
        CancellationTokenSource cts;
        lock (_scheduleLock)
        {
            if (_disposed) return;
            _scheduleCts?.Cancel();
            cts = new CancellationTokenSource();
            _scheduleCts = cts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var firstIteration = true;
                while (!cts.Token.IsCancellationRequested)
                {
                    if (firstIteration && checkImmediatelyOnStart)
                    {
                        await PerformCheckAsync(_now(), isManual: false, cts.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        await CheckIfDueAsync(cancellationToken: cts.Token).ConfigureAwait(false);
                    }

                    firstIteration = false;
                    var now = _now();
                    var nextWake = UpdatePolicy.NextWakeDate(LastCheck, StoredRelease, now);
                    var delay = nextWake - now;
                    if (delay < TimeSpan.FromSeconds(1)) delay = TimeSpan.FromSeconds(1);
                    await Task.Delay(delay, cts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                lock (_scheduleLock)
                {
                    if (ReferenceEquals(_scheduleCts, cts))
                    {
                        _scheduleCts = null;
                    }
                }

                cts.Dispose();
            }
        });
    }

    private void HandleBecameReachable()
    {
        var now = _now();
        if (!_enabled || IsChecking || !UpdatePolicy.IsCheckDue(LastCheck, now)) return;
        if (_lastReachabilityRetry is not null && (now - _lastReachabilityRetry.Value) < ReachabilityRetryInterval)
        {
            return;
        }

        _lastReachabilityRetry = now;
        _ = PerformCheckAsync(now, isManual: false, CancellationToken.None);
    }

    private async Task PerformCheckAsync(DateTimeOffset now, bool isManual, CancellationToken cancellationToken)
    {
        if (IsInstalling || !_checkGate.Wait(0)) return;
        IsChecking = true;
        if (isManual)
        {
            IsStatusError = false;
            StatusMessage = "Checking for updates…";
        }

        try
        {
            var release = await _checker.FetchLatestReleaseAsync(cancellationToken).ConfigureAwait(false);
            if (!_enabled && !isManual) return;

            SaveRelease(release, now);

            if (isManual)
            {
                // Manual checks un-dismiss the latest version so the user can install a previously dismissed release.
                _settings.Remove(StorageKeys.Update.DismissedVersion);
                var update = UpdatePolicy.AvailableUpdate(
                    currentVersion: _currentVersion,
                    release: release,
                    dismissedVersion: null,
                    now: now);
                AvailableUpdate = update;

                IsStatusError = false;
                StatusMessage = update is not null
                    ? $"Version {update.Version} is available."
                    : $"You're up to date (v{_currentVersion}).";
            }
            else
            {
                Reevaluate(now);
            }
        }
        catch (Exception ex)
        {
            if (isManual)
            {
                IsStatusError = true;
                StatusMessage = $"Update check failed: {ex.Message}";
            }
        }
        finally
        {
            IsChecking = false;
            _checkGate.Release();
        }
    }

    private void SaveRelease(ReleaseInfo release, DateTimeOffset checkedAt)
    {
        _settings.SetString(StorageKeys.Update.LatestVersion, release.Version);
        _settings.SetDateTimeOffset(StorageKeys.Update.LatestPublishedAt, release.PublishedAt);
        SetOrRemoveString(StorageKeys.Update.LatestReleasePageUrl, release.ReleasePageUrl);
        SetOrRemoveString(StorageKeys.Update.LatestInstallerAssetName, release.InstallerAssetName);
        SetOrRemoveString(StorageKeys.Update.LatestInstallerDownloadUrl, release.InstallerDownloadUrl);
        SetOrRemoveString(StorageKeys.Update.LatestChecksumsDownloadUrl, release.ChecksumsDownloadUrl);
        _settings.SetDateTimeOffset(StorageKeys.Update.LastCheck, checkedAt);
    }

    private void SetOrRemoveString(string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            _settings.Remove(key);
        }
        else
        {
            _settings.SetString(key, value);
        }
    }

    private DateTimeOffset? LastCheck =>
        _settings.GetDateTimeOffset(StorageKeys.Update.LastCheck);

    private ReleaseInfo? StoredRelease
    {
        get
        {
            var version = _settings.GetString(StorageKeys.Update.LatestVersion);
            var publishedAt = _settings.GetDateTimeOffset(StorageKeys.Update.LatestPublishedAt);
            if (version is null || publishedAt is null) return null;
            return new ReleaseInfo(
                Version: version,
                PublishedAt: publishedAt.Value,
                ReleasePageUrl: _settings.GetString(StorageKeys.Update.LatestReleasePageUrl),
                InstallerAssetName: _settings.GetString(StorageKeys.Update.LatestInstallerAssetName),
                InstallerDownloadUrl: _settings.GetString(StorageKeys.Update.LatestInstallerDownloadUrl),
                ChecksumsDownloadUrl: _settings.GetString(StorageKeys.Update.LatestChecksumsDownloadUrl));
        }
    }

    public void Dispose()
    {
        lock (_scheduleLock)
        {
            if (_disposed) return;
            _disposed = true;
            _scheduleCts?.Cancel();
            _scheduleCts = null;
        }

        if (_networkMonitor is not null)
        {
            _networkMonitor.BecameReachable -= HandleBecameReachable;
        }
    }
}
