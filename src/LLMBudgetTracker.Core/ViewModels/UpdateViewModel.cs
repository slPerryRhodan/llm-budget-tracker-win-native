using CommunityToolkit.Mvvm.ComponentModel;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;

namespace LLMBudgetTracker.Core.ViewModels;

public sealed class UpdateViewModel : ObservableObject, IDisposable
{
    public const string UpdateCommand = "winget upgrade --id LLMBudgetTracker";
    public static readonly TimeSpan ReachabilityRetryInterval = TimeSpan.FromHours(1);

    private readonly ISettingsStore _settings;
    private readonly IUpdateChecking _checker;
    private readonly INetworkMonitor? _networkMonitor;
    private readonly IClipboardService? _clipboard;
    private readonly string _currentVersion;
    private readonly Func<DateTimeOffset> _now;

    private AvailableUpdate? _availableUpdate;
    private bool _enabled;
    private CancellationTokenSource? _scheduleCts;
    private DateTimeOffset? _lastReachabilityRetry;
    private bool _isChecking;
    private bool _hasStarted;

    public UpdateViewModel(
        ISettingsStore settings,
        IUpdateChecking? checker = null,
        string? currentVersion = null,
        INetworkMonitor? networkMonitor = null,
        IClipboardService? clipboard = null,
        Func<DateTimeOffset>? now = null)
    {
        _settings = settings;
        _checker = checker ?? new UpdateChecker();
        _currentVersion = currentVersion ?? UpdateChecker.AppVersion;
        _networkMonitor = networkMonitor;
        _clipboard = clipboard;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _enabled = _settings.GetBool(StorageKeys.Update.CheckEnabled) ?? true;
    }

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
            StartSchedule();
        }
    }

    public void Dismiss()
    {
        if (AvailableUpdate is null) return;
        _settings.SetString(StorageKeys.Update.DismissedVersion, AvailableUpdate.Version);
        Reevaluate();
    }

    public void CopyCommands() =>
        _clipboard?.SetText(UpdateCommand);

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

        await PerformCheckAsync(reference, cancellationToken).ConfigureAwait(false);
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
                StartSchedule();
            }
        }
        else
        {
            _scheduleCts?.Cancel();
            _scheduleCts = null;
        }

        Reevaluate();
    }

    private void StartSchedule()
    {
        _scheduleCts?.Cancel();
        var cts = new CancellationTokenSource();
        _scheduleCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                while (!cts.Token.IsCancellationRequested)
                {
                    await CheckIfDueAsync(cancellationToken: cts.Token).ConfigureAwait(false);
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
        });
    }

    private void HandleBecameReachable()
    {
        var now = _now();
        if (!_enabled || _isChecking || !UpdatePolicy.IsCheckDue(LastCheck, now)) return;
        if (_lastReachabilityRetry is not null && (now - _lastReachabilityRetry.Value) < ReachabilityRetryInterval)
        {
            return;
        }

        _lastReachabilityRetry = now;
        _ = PerformCheckAsync(now, CancellationToken.None);
    }

    private async Task PerformCheckAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (_isChecking) return;
        _isChecking = true;
        try
        {
            var release = await _checker.FetchLatestReleaseAsync(cancellationToken).ConfigureAwait(false);
            if (!_enabled) return;
            _settings.SetString(StorageKeys.Update.LatestVersion, release.Version);
            _settings.SetDateTimeOffset(StorageKeys.Update.LatestPublishedAt, release.PublishedAt);
            _settings.SetDateTimeOffset(StorageKeys.Update.LastCheck, now);
            Reevaluate(now);
        }
        catch
        {
            // Ignore transient update check failures
        }
        finally
        {
            _isChecking = false;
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
            return new ReleaseInfo(version, publishedAt.Value);
        }
    }

    public void Dispose()
    {
        _scheduleCts?.Cancel();
        _scheduleCts?.Dispose();
        if (_networkMonitor is not null)
        {
            _networkMonitor.BecameReachable -= HandleBecameReachable;
        }
    }
}
