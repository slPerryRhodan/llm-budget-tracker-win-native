using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;

namespace LLMBudgetTracker.Core.ViewModels;

public sealed record AntigravityTraySlotState(
    string SlotKey,
    string BucketId,
    string BadgeText,
    TrayDisplayState DisplayState,
    string TooltipTitle,
    string TooltipBody);

public sealed class AntigravityViewModel : ObservableObject, IDisposable
{
    public const string ProviderTitle = "Antigravity / Gemini";

    private readonly ISettingsStore _settings;
    private readonly IEncryptedStore _encryptedStore;
    private readonly IAntigravityCliClient _cli;
    private readonly INotificationService? _notifications;
    private readonly DevModeSettings _devMode;
    private readonly RequestLogger _requestLogger;
    private readonly Func<DateTimeOffset> _now;
    private readonly DiagnosticLoggingMode _diagnosticLoggingMode;
    private readonly AntigravityNotificationEvaluator _notificationEvaluator = new();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly SemaphoreSlim _modelsGate = new(1, 1);

    private bool _isEnabled;
    private string _cliPath;
    private AntigravityTrayMode _trayMode;
    private string _pinnedBucketId;
    private IReadOnlyList<string> _extraTrayBuckets;
    private bool _notificationsEnabled;

    private AntigravityUsageSnapshot? _snapshot;
    private IReadOnlyDictionary<string, AntigravityPacing> _pacingByBucket = new Dictionary<string, AntigravityPacing>();
    private IReadOnlyList<AntigravityHistoryEntry> _history = [];
    private IReadOnlyList<AntigravityModelVariant> _availableModels = [];
    private bool _isLoadingModels;
    private string? _modelsError;
    private AppLoadState _appState = AppLoadState.NotConfigured;
    private bool _isLoading;
    private string? _errorMessage;
    private DateTimeOffset? _lastUpdated;
    private string? _resolvedCliPath;

    public AntigravityViewModel(
        ISettingsStore settings,
        IEncryptedStore encryptedStore,
        IAntigravityCliClient cli,
        DevModeSettings devMode,
        RequestLogger requestLogger,
        INotificationService? notifications = null,
        Func<DateTimeOffset>? now = null)
    {
        _settings = settings;
        _encryptedStore = encryptedStore;
        _cli = cli;
        _devMode = devMode;
        _requestLogger = requestLogger;
        _notifications = notifications;
        _now = now ?? (() => DateTimeOffset.Now);

#if DEBUG
        _diagnosticLoggingMode = DiagnosticLoggingMode.Full;
#else
        _diagnosticLoggingMode = DiagnosticLoggingMode.Disabled;
#endif

        _cliPath = _settings.GetString(StorageKeys.Antigravity.CliPath) ?? "";
        _resolvedCliPath = _cli.DetectCliPath(string.IsNullOrWhiteSpace(_cliPath) ? null : _cliPath);
        _isEnabled = _settings.GetBool(StorageKeys.Antigravity.Enabled) ?? (_resolvedCliPath is not null);
        _trayMode = AntigravityTrayModeExtensions.Parse(_settings.GetString(StorageKeys.Antigravity.TrayMode));
        _pinnedBucketId = _settings.GetString(StorageKeys.Antigravity.PinnedBucketId) ?? FloatingMetricKeys.Gemini5h;
        _extraTrayBuckets = ParseBucketList(_settings.GetString(StorageKeys.Antigravity.ExtraTrayBuckets))
            ?? [FloatingMetricKeys.Gemini5h, FloatingMetricKeys.GeminiWeekly];
        _notificationsEnabled = _settings.GetBool(StorageKeys.Antigravity.NotificationsEnabled) ?? false;

        if (!_devMode.IsEnabled)
        {
            _history = AntigravitySnapshotCache.Load(_encryptedStore);
        }

        _devMode.PropertyChanged += OnDevModePropertyChanged;
        _appState = _isEnabled ? AppLoadState.Loading : AppLoadState.NotConfigured;
    }

    private void OnDevModePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DevModeSettings.IsEnabled))
        {
            OnPropertyChanged(nameof(IsConfigured));
            OnPropertyChanged(nameof(IsActive));
            NotifyVisualProperties();
        }
    }

    public bool IsConfigured => _devMode.IsEnabled || !string.IsNullOrWhiteSpace(_resolvedCliPath);

    public bool IsActive => _isEnabled && IsConfigured;

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (SetProperty(ref _isEnabled, value))
            {
                _settings.SetBool(StorageKeys.Antigravity.Enabled, value);
                if (!value)
                {
                    AppState = AppLoadState.NotConfigured;
                }
                OnPropertyChanged(nameof(IsActive));
                NotifyVisualProperties();
            }
        }
    }

    public string CliPath
    {
        get => _cliPath;
        set
        {
            var trimmed = value?.Trim() ?? "";
            if (SetProperty(ref _cliPath, trimmed))
            {
                _settings.SetString(StorageKeys.Antigravity.CliPath, trimmed);
                ResolvedCliPath = _cli.DetectCliPath(string.IsNullOrWhiteSpace(trimmed) ? null : trimmed);
            }
        }
    }

    public void RefreshCliDetection() =>
        ResolvedCliPath = _cli.DetectCliPath(string.IsNullOrWhiteSpace(_cliPath) ? null : _cliPath);

    public string? ResolvedCliPath
    {
        get => _resolvedCliPath;
        private set
        {
            if (SetProperty(ref _resolvedCliPath, value))
            {
                OnPropertyChanged(nameof(IsConfigured));
                OnPropertyChanged(nameof(IsActive));
            }
        }
    }

    public AntigravityTrayMode TrayMode
    {
        get => _trayMode;
        set
        {
            if (SetProperty(ref _trayMode, value))
            {
                _settings.SetString(StorageKeys.Antigravity.TrayMode, value.ToStorageValue());
                NotifyVisualProperties();
            }
        }
    }

    public string PinnedBucketId
    {
        get => _pinnedBucketId;
        set
        {
            if (SetProperty(ref _pinnedBucketId, value))
            {
                _settings.SetString(StorageKeys.Antigravity.PinnedBucketId, value);
                NotifyVisualProperties();
            }
        }
    }

    public IReadOnlyList<string> ExtraTrayBuckets
    {
        get => _extraTrayBuckets;
        set
        {
            var normalized = value.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (normalized.Count == 0)
            {
                normalized.Add(FloatingMetricKeys.Gemini5h);
            }

            _extraTrayBuckets = normalized;
            _settings.SetString(StorageKeys.Antigravity.ExtraTrayBuckets, string.Join(",", normalized));
            OnPropertyChanged();
            NotifyVisualProperties();
        }
    }

    public bool NotificationsEnabled
    {
        get => _notificationsEnabled;
        set
        {
            if (SetProperty(ref _notificationsEnabled, value))
            {
                _settings.SetBool(StorageKeys.Antigravity.NotificationsEnabled, value);
            }
        }
    }

    public AntigravityUsageSnapshot? Snapshot
    {
        get => _snapshot;
        private set
        {
            if (SetProperty(ref _snapshot, value))
            {
                NotifyVisualProperties();
            }
        }
    }

    public IReadOnlyDictionary<string, AntigravityPacing> PacingByBucket
    {
        get => _pacingByBucket;
        private set => SetProperty(ref _pacingByBucket, value);
    }

    public IReadOnlyList<AntigravityHistoryEntry> History
    {
        get => _history;
        private set => SetProperty(ref _history, value);
    }

    public IReadOnlyList<AntigravityModelVariant> AvailableModels
    {
        get => _availableModels;
        private set => SetProperty(ref _availableModels, value);
    }

    public bool IsLoadingModels
    {
        get => _isLoadingModels;
        private set => SetProperty(ref _isLoadingModels, value);
    }

    public string? ModelsError
    {
        get => _modelsError;
        private set => SetProperty(ref _modelsError, value);
    }

    public AppLoadState AppState
    {
        get => _appState;
        private set
        {
            if (SetProperty(ref _appState, value))
            {
                NotifyVisualProperties();
            }
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    public DateTimeOffset? LastUpdated
    {
        get => _lastUpdated;
        private set
        {
            if (SetProperty(ref _lastUpdated, value))
            {
                OnPropertyChanged(nameof(RelativeLastUpdated));
            }
        }
    }

    public string RelativeLastUpdated
    {
        get
        {
            if (LastUpdated is null) return "";
            var elapsed = (int)(_now() - LastUpdated.Value).TotalSeconds;
            if (elapsed < 60) return "just now";
            if (elapsed < 3600) return $"{elapsed / 60} min ago";
            return $"{elapsed / 3600} hr ago";
        }
    }

    public string? ActiveModel => Snapshot?.ActiveModel ?? _cli.ReadActiveModelSetting();

    public AntigravityPacing? GetPacing(string bucketId) =>
        PacingByBucket.TryGetValue(bucketId, out var pacing) ? pacing : null;

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (!IsEnabled)
        {
            AppState = AppLoadState.NotConfigured;
            ErrorMessage = null;
            IsLoading = false;
            return;
        }

        if (_devMode.IsEnabled)
        {
            AppState = Snapshot is null ? AppLoadState.Loading : AppLoadState.Refreshing;
            IsLoading = true;
            InjectDevData();
            IsLoading = false;
            AppState = AppLoadState.Loaded;
            return;
        }

        if (!_refreshGate.Wait(0)) return;

        AppState = Snapshot is null ? AppLoadState.Loading : AppLoadState.Refreshing;
        IsLoading = true;
        ErrorMessage = null;

        try
        {
            var customPath = string.IsNullOrWhiteSpace(CliPath) ? null : CliPath;
            var result = await _cli.FetchUsageAsync(customPath, cancellationToken).ConfigureAwait(false);
            ResolvedCliPath = result.ResolvedCliPath;
            ApplySnapshot(result.Snapshot, recordHistory: true);

            LogDiagnostic(
                endpoint: "agy usage --json",
                responseBody: result.RawJson,
                errorMessage: null,
                snapshot: result.Snapshot);

            AppState = AppLoadState.Loaded;
            ErrorMessage = null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (FileNotFoundException ex)
        {
            AppState = AppLoadState.NotConfigured;
            ErrorMessage = ex.Message;
            LogDiagnostic("agy usage --json", "", ex.Message, null);
        }
        catch (UnauthorizedAccessException ex)
        {
            AppState = AppLoadState.AuthError;
            ErrorMessage = ex.Message;
            LogDiagnostic("agy usage --json", "", ex.Message, null);
        }
        catch (TimeoutException ex)
        {
            AppState = AppLoadState.NetworkError;
            ErrorMessage = ex.Message;
            LogDiagnostic("agy usage --json", "", ex.Message, null);
        }
        catch (System.Text.Json.JsonException ex)
        {
            AppState = AppLoadState.InvalidData;
            ErrorMessage = $"Could not parse agy usage JSON: {ex.Message}";
            LogDiagnostic("agy usage --json", "", ex.Message, null);
        }
        catch (Exception ex)
        {
            AppState = AppLoadState.UnknownError;
            ErrorMessage = ex.Message;
            LogDiagnostic("agy usage --json", "", ex.Message, null);
        }
        finally
        {
            IsLoading = false;
            _refreshGate.Release();
        }
    }

    public async Task LoadModelsAsync(CancellationToken cancellationToken = default)
    {
        if (_devMode.IsEnabled)
        {
            AvailableModels = BuildDevModels();
            ModelsError = null;
            return;
        }

        if (!_modelsGate.Wait(0)) return;

        IsLoadingModels = true;
        ModelsError = null;
        try
        {
            var customPath = string.IsNullOrWhiteSpace(CliPath) ? null : CliPath;
            var models = await _cli.FetchModelsAsync(customPath, cancellationToken).ConfigureAwait(false);
            AvailableModels = models;
            if (models.Count == 0)
            {
                ModelsError = "No models returned by `agy models`.";
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            ModelsError = ex.Message;
        }
        finally
        {
            IsLoadingModels = false;
            _modelsGate.Release();
        }
    }

    public async Task<AntigravityCliTestResult> TestConnectionAsync(
        string? customCliPath = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var path = string.IsNullOrWhiteSpace(customCliPath) ? null : customCliPath.Trim();
            var result = await _cli.FetchUsageAsync(path, cancellationToken).ConfigureAwait(false);
            var snap = result.Snapshot;
            var bucketCount = snap.AllBuckets.Count;
            var groupCount = snap.Groups.Count;
            var modelNote = string.IsNullOrWhiteSpace(snap.ActiveModel) ? "" : $" · Active: {snap.ActiveModel}";
            return new AntigravityCliTestResult(
                Success: true,
                Message: $"Connected ({groupCount} groups, {bucketCount} buckets){modelNote}",
                ResolvedCliPath: result.ResolvedCliPath,
                GroupCount: groupCount,
                BucketCount: bucketCount,
                ActiveModel: snap.ActiveModel);
        }
        catch (Exception ex)
        {
            return new AntigravityCliTestResult(
                Success: false,
                Message: ex.Message,
                ResolvedCliPath: _cli.DetectCliPath(customCliPath),
                GroupCount: 0,
                BucketCount: 0,
                ActiveModel: null);
        }
    }

    public void ClearHistory()
    {
        History = [];
        AntigravitySnapshotCache.Clear(_encryptedStore);
    }

    // MARK: - Tray & Floating Widget Projections

    public IReadOnlyList<AntigravityTraySlotState> GetTraySlots(bool showRemaining, bool includeBadge)
    {
        if (!IsActive) return [];

        if (TrayMode == AntigravityTrayMode.SeparateIconPerMetric)
        {
            var slots = new List<AntigravityTraySlotState>();
            foreach (var bucketId in ExtraTrayBuckets)
            {
                var state = BuildTrayStateForBucket(bucketId, showRemaining);
                var badge = FloatingMetricKeys.TrayBadge(bucketId);
                slots.Add(new AntigravityTraySlotState(
                    SlotKey: $"ag:{bucketId}",
                    BucketId: bucketId,
                    BadgeText: badge,
                    DisplayState: state,
                    TooltipTitle: $"{ProviderTitle} — {FloatingMetricKeys.DisplayName(bucketId)}",
                    TooltipBody: BuildTooltipBody(bucketId, showRemaining)));
            }

            return slots;
        }

        var selectedBucket = SelectPrimaryBucket();
        var selectedId = selectedBucket?.Id ?? PinnedBucketId;
        var primaryBadge = !includeBadge
            ? ""
            : TrayMode == AntigravityTrayMode.SinglePinnedBucket
                ? FloatingMetricKeys.TrayBadge(selectedId)
                : "G";

        return
        [
            new AntigravityTraySlotState(
                SlotKey: "antigravity",
                BucketId: selectedId,
                BadgeText: primaryBadge,
                DisplayState: BuildTrayStateForBucket(selectedId, showRemaining),
                TooltipTitle: ProviderTitle,
                TooltipBody: BuildTooltipBody(focusBucketId: null, showRemaining))
        ];
    }

    public IReadOnlyList<FloatingWidgetRow> GetFloatingWidgetRows(
        IReadOnlySet<string> enabledMetricKeys,
        bool showRemaining)
    {
        if (!IsActive) return [];

        var rows = new List<FloatingWidgetRow>();
        foreach (var key in FloatingMetricKeys.AllOrdered)
        {
            if (key == FloatingMetricKeys.LiteLLM || !enabledMetricKeys.Contains(key))
            {
                continue;
            }

            var state = BuildTrayStateForBucket(key, showRemaining);
            var bucket = Snapshot?.FindBucket(key);
            var text = bucket is not null
                ? bucket.FormatPercent(showRemaining)
                : state.CompactText;

            rows.Add(new FloatingWidgetRow(
                MetricKey: key,
                ShortLabel: FloatingMetricKeys.ShortLabel(key),
                DisplayText: text,
                Progress: state.Progress,
                PacingStatus: state.PacingStatus,
                IsError: state.IsError,
                HasProgress: state.HasProgress,
                Provider: ProviderKind.Antigravity));
        }

        return rows;
    }

    public string BuildTooltipBody(string? focusBucketId, bool showRemaining)
    {
        if (AppState == AppLoadState.NotConfigured)
        {
            return string.IsNullOrWhiteSpace(ErrorMessage)
                ? "Antigravity CLI not found\nInstall `agy` or configure its path in Settings."
                : ErrorMessage!;
        }

        if (AppState == AppLoadState.AuthError)
        {
            return "Antigravity CLI not signed in\nRun `agy login` in a terminal.";
        }

        if (AppState is AppLoadState.NetworkError or AppLoadState.InvalidData or AppLoadState.UnknownError && Snapshot is null)
        {
            return ErrorMessage ?? "Could not fetch Antigravity usage.";
        }

        if (Snapshot is null)
        {
            return "Loading Antigravity quota…";
        }

        var now = _now();
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(Snapshot.ActiveModel))
        {
            lines.Add($"Active model: {Snapshot.ActiveModel}");
        }

        if (focusBucketId is not null && Snapshot.FindBucket(focusBucketId) is { } focus)
        {
            var pacing = GetPacing(focus.Id);
            var pctLabel = showRemaining
                ? $"{focus.FormatPercent(true)} left"
                : $"{focus.FormatPercent(false)} used";
            lines.Add($"{focus.ShortWindowLabel}: {pctLabel}");
            lines.Add(focus.FormatResetCountdown(now));
            if (pacing is not null)
            {
                lines.Add($"Status: {pacing.Status.Label()}");
            }

            return string.Join("\n", lines);
        }

        foreach (var group in Snapshot.Groups)
        {
            if (group.IsUnused)
            {
                lines.Add($"{group.Name}: 100% ready");
                continue;
            }

            foreach (var bucket in group.Buckets)
            {
                var pct = showRemaining
                    ? $"{bucket.FormatPercent(true)} left"
                    : $"{bucket.FormatPercent(false)} used";
                var reset = bucket.ResetTime is not null ? $" ({bucket.FormatResetCountdown(now)})" : "";
                lines.Add($"{FloatingMetricKeys.ShortLabel(bucket.Id)} {group.Name}: {pct}{reset}");
            }
        }

        if (lines.Count == 0 && !string.IsNullOrWhiteSpace(Snapshot.InformationalSummary))
        {
            lines.Add(Snapshot.InformationalSummary);
        }

        return string.Join("\n", lines);
    }

    public AntigravityQuotaBucket? SelectPrimaryBucket()
    {
        if (Snapshot is null) return null;

        if (TrayMode == AntigravityTrayMode.SinglePinnedBucket &&
            Snapshot.FindBucket(PinnedBucketId) is { } pinned)
        {
            return pinned;
        }

        return Snapshot.MostConstrainedBucket();
    }

    public TrayDisplayState BuildTrayStateForBucket(string bucketId, bool showRemaining)
    {
        switch (AppState)
        {
            case AppLoadState.NotConfigured:
                return new TrayDisplayState("--", 0.0, PacingStatus.Unknown, IsError: false, HasProgress: false);
            case AppLoadState.Loading when Snapshot is null:
            case AppLoadState.Offline when Snapshot is null:
                return new TrayDisplayState("...", 0.0, PacingStatus.Unknown, IsError: false, HasProgress: false);
            case AppLoadState.AuthError:
            case AppLoadState.NetworkError:
            case AppLoadState.InvalidData:
            case AppLoadState.UnknownError when Snapshot is null:
                return new TrayDisplayState("!", 0.0, PacingStatus.Unknown, IsError: true, HasProgress: false);
        }

        var bucket = Snapshot?.FindBucket(bucketId) ?? Snapshot?.MostConstrainedBucket();
        if (bucket is null)
        {
            return new TrayDisplayState("--", 0.0, PacingStatus.Unknown, IsError: false, HasProgress: false);
        }

        var pacing = GetPacing(bucket.Id);
        var status = pacing?.Status ?? PacingStatus.UnderPace;
        var progress = showRemaining ? bucket.ClampedRemaining : bucket.UsedFraction;
        var compactText = bucket.FormatCompactPercent(showRemaining);

        return new TrayDisplayState(
            CompactText: compactText,
            Progress: Math.Clamp(progress, 0.0, 1.0),
            PacingStatus: status,
            IsError: false,
            HasProgress: true);
    }

    // MARK: - Private Helpers

    private void ApplySnapshot(AntigravityUsageSnapshot snapshot, bool recordHistory)
    {
        var now = _now();
        var pacingMap = new Dictionary<string, AntigravityPacing>(StringComparer.OrdinalIgnoreCase);
        foreach (var bucket in snapshot.AllBuckets)
        {
            pacingMap[bucket.Id] = AntigravityPacing.Make(bucket, now);
        }

        PacingByBucket = pacingMap;
        Snapshot = snapshot;
        LastUpdated = now;

        if (recordHistory)
        {
            History = AntigravitySnapshotCache.Record(_encryptedStore, History, snapshot);
        }

        var alerts = _notificationEvaluator.Evaluate(snapshot, NotificationsEnabled);
        if (_notifications is not null)
        {
            foreach (var alert in alerts)
            {
                _notifications.Show(alert.Title, alert.Message, alert.IsWarning);
            }
        }
    }

    private void InjectDevData()
    {
        var now = _now();
        var g5hRem = Math.Clamp(_devMode.AgGemini5hRemainingPct / 100.0, 0.0, 1.0);
        var gWkRem = Math.Clamp(_devMode.AgGeminiWeeklyRemainingPct / 100.0, 0.0, 1.0);
        var tp5hRem = Math.Clamp(_devMode.AgThirdParty5hRemainingPct / 100.0, 0.0, 1.0);
        var tpWkRem = Math.Clamp(_devMode.AgThirdPartyWeeklyRemainingPct / 100.0, 0.0, 1.0);

        var geminiGroup = new AntigravityQuotaGroup(
            Name: "Gemini Models",
            Description: "Models within this group: Gemini Neon, Gemini Carbon, Gemini Helium, Gemini Hydrogen, Orchestrator (Neon), Orchestrator (Carbon)",
            Models: ["Gemini Neon", "Gemini Carbon", "Gemini Helium", "Gemini Hydrogen", "Orchestrator (Neon)", "Orchestrator (Carbon)"],
            Buckets:
            [
                new AntigravityQuotaBucket(
                    Id: FloatingMetricKeys.Gemini5h,
                    Name: "Five Hour Limit Remaining",
                    Window: "5h",
                    RemainingFraction: g5hRem,
                    ResetTime: g5hRem < 0.9999 ? now.AddHours(_devMode.AgGemini5hResetHours) : null,
                    Description: g5hRem < 0.9999 ? "Simulated 5-hour Gemini quota window." : null),
                new AntigravityQuotaBucket(
                    Id: FloatingMetricKeys.GeminiWeekly,
                    Name: "Weekly Limit Remaining",
                    Window: "weekly",
                    RemainingFraction: gWkRem,
                    ResetTime: gWkRem < 0.9999 ? now.AddDays(_devMode.AgGeminiWeeklyResetDays) : null,
                    Description: gWkRem < 0.9999 ? "Simulated weekly Gemini quota window." : null)
            ]);

        var thirdPartyGroup = new AntigravityQuotaGroup(
            Name: "Claude and GPT models",
            Description: "Models within this group: Claude Opus 5.5, Claude Sonnet 5.5",
            Models: ["Claude Opus 5.5", "Claude Sonnet 5.5"],
            Buckets:
            [
                new AntigravityQuotaBucket(
                    Id: FloatingMetricKeys.ThirdParty5h,
                    Name: "Five Hour Limit Remaining",
                    Window: "5h",
                    RemainingFraction: tp5hRem,
                    ResetTime: tp5hRem < 0.9999 ? now.AddHours(2.5) : null,
                    Description: tp5hRem < 0.9999 ? "Simulated 5-hour 3P quota window." : null),
                new AntigravityQuotaBucket(
                    Id: FloatingMetricKeys.ThirdPartyWeekly,
                    Name: "Weekly Limit Remaining",
                    Window: "weekly",
                    RemainingFraction: tpWkRem,
                    ResetTime: tpWkRem < 0.9999 ? now.AddDays(4.0) : null,
                    Description: tpWkRem < 0.9999 ? "Simulated weekly 3P quota window." : null)
            ]);

        var snap = new AntigravityUsageSnapshot(
            CapturedAt: now,
            Description: "Simulated Antigravity quota data (Developer Mode).",
            Groups: [geminiGroup, thirdPartyGroup],
            ActiveModel: "Gemini Neon (High)");

        // Synthesize 24h trend history ending at current simulated levels.
        var syntheticHistory = new List<AntigravityHistoryEntry>();
        const int points = 16;
        for (var i = points - 1; i >= 0; i--)
        {
            var t = now.ToUniversalTime().AddMinutes(-i * 30);
            var ratio = (double)(points - 1 - i) / (points - 1);
            var h5 = Math.Clamp(1.0 - (1.0 - g5hRem) * ratio, 0.0, 1.0);
            var wk = Math.Clamp(Math.Min(1.0, gWkRem + (1.0 - gWkRem) * 0.25 * (1.0 - ratio)), 0.0, 1.0);
            syntheticHistory.Add(new AntigravityHistoryEntry(
                CapturedAtUtc: t,
                RemainingFractions: new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
                {
                    [FloatingMetricKeys.Gemini5h] = h5,
                    [FloatingMetricKeys.GeminiWeekly] = wk,
                    [FloatingMetricKeys.ThirdParty5h] = tp5hRem,
                    [FloatingMetricKeys.ThirdPartyWeekly] = tpWkRem
                },
                ResetTimesUtc: new Dictionary<string, DateTimeOffset?>(StringComparer.OrdinalIgnoreCase)));
        }

        History = syntheticHistory;
        ApplySnapshot(snap, recordHistory: false);
    }

    private static IReadOnlyList<AntigravityModelVariant> BuildDevModels() =>
    [
        new("gemini-4-neon-xhigh", "Gemini Neon (XHigh)", "Gemini Neon", "XHigh"),
        new("gemini-4-neon-high", "Gemini Neon (High)", "Gemini Neon", "High"),
        new("gemini-4-neon-medium", "Gemini Neon (Medium)", "Gemini Neon", "Medium"),
        new("gemini-4-neon-low", "Gemini Neon (Low)", "Gemini Neon", "Low"),
        new("gemini-4-carbon-high", "Gemini Carbon (High)", "Gemini Carbon", "High"),
        new("gemini-4-carbon-medium", "Gemini Carbon (Medium)", "Gemini Carbon", "Medium"),
        new("gemini-4-hydrogen-high", "Gemini Hydrogen (High)", "Gemini Hydrogen", "High"),
        new("gemini-pro-orchestrator-neon", "Orchestrator (Neon)", "Orchestrator (Neon)", null),
        new("claude-opus-5-5-high", "Claude Opus 5.5 (High)", "Claude Opus 5.5", "High"),
        new("claude-sonnet-5-5-high", "Claude Sonnet 5.5 (High)", "Claude Sonnet 5.5", "High")
    ];

    private void LogDiagnostic(
        string endpoint,
        string responseBody,
        string? errorMessage,
        AntigravityUsageSnapshot? snapshot)
    {
        if (_diagnosticLoggingMode != DiagnosticLoggingMode.Full) return;

        var fields = new List<ApiRequestLog.ExtractedField>();
        if (snapshot is not null)
        {
            fields.Add(new("groups", snapshot.Groups.Count.ToString(CultureInfo.InvariantCulture)));
            foreach (var b in snapshot.AllBuckets)
            {
                fields.Add(new(b.Id, $"{b.RemainingPercent.ToString("F1", CultureInfo.InvariantCulture)}% left"));
            }

            if (!string.IsNullOrWhiteSpace(snapshot.ActiveModel))
            {
                fields.Add(new("active_model", snapshot.ActiveModel));
            }
        }

        var sanitizedBody = string.IsNullOrEmpty(responseBody)
            ? string.Empty
            : ResponseSanitizer.Sanitize(responseBody);
        var sanitizedError = string.IsNullOrEmpty(errorMessage)
            ? errorMessage
            : ResponseSanitizer.Sanitize(errorMessage);

        _requestLogger.Add(new ApiRequestLog(
            Id: Guid.NewGuid(),
            Timestamp: _now().ToUniversalTime(),
            Endpoint: endpoint,
            RequestUrl: ResolvedCliPath ?? "agy",
            RequestMethod: "CLI",
            RequestHeaders: new Dictionary<string, string>(),
            RequestQueryParams: new Dictionary<string, string>(),
            StatusCode: errorMessage is null ? 0 : 1,
            ResponseBody: sanitizedBody,
            ErrorMessage: sanitizedError,
            ExtractedFields: fields));
    }

    private void NotifyVisualProperties()
    {
        OnPropertyChanged(nameof(ActiveModel));
        OnPropertyChanged(nameof(RelativeLastUpdated));
    }

    private static IReadOnlyList<string>? ParseBucketList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var items = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return items.Count > 0 ? items : null;
    }

    public void Dispose()
    {
        _devMode.PropertyChanged -= OnDevModePropertyChanged;
    }
}
