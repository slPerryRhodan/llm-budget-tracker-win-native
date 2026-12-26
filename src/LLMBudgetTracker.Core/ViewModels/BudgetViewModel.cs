using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;

namespace LLMBudgetTracker.Core.ViewModels;

public sealed class BudgetViewModel : ObservableObject, IDisposable
{
    private readonly ISettingsStore _settings;
    private readonly ISecretStore _secrets;
    private readonly IEncryptedStore _encryptedStore;
    private readonly INetworkMonitor _networkMonitor;
    private readonly IAppLifecycleService _lifecycle;
    private readonly ApiService _api;
    private readonly Func<DateTimeOffset> _now;
    private readonly DiagnosticLoggingMode _diagnosticLoggingMode;

    private string _endpointUrl;
    private int _updateIntervalMinutes;
    private MenuBarDisplayMode _displayMode;
    private MenuBarIconStyle _iconStyle;
    private MenuBarLinePosition _linePosition;
    private bool _dailyActivityEnabled;
    private bool _showRemaining;
    private bool _floatingWidgetEnabled;
    private bool _floatingWidgetTopmost;
    private double _floatingWidgetOpacity;
    private bool _floatingWidgetDockedToTaskbar;
    private bool _floatingWidgetTaskbarLocked;
    private TaskbarWidgetLayoutMode _taskbarWidgetLayout;
    private DockedWidgetVisualStyle _dockedWidgetStyle;
    private bool _hideSystemTrayIcons;
    private bool _liteLLMEnabled;
    private ProviderKind _activeProviderTab;
    private IReadOnlySet<string> _floatingWidgetMetrics;
    private Func<CancellationToken, Task>? _secondaryRefreshCallback;

    private BudgetInfo? _budgetInfo;
    private BudgetInfo? _sharedTeamBudget;
    private IReadOnlyList<SpendLog> _spendLogs = [];
    private IReadOnlyList<DailySpendData> _dailyActivity = [];
    private AppLoadState _appState = AppLoadState.Loading;
    private bool _isLoading;
    private string? _errorMessage;
    private DateTimeOffset? _lastUpdated;
    private PacingInfo? _pacingInfo;
    private DateTimeOffset? _rateLimitedUntil;

    private volatile IReadOnlyList<DailySpendAmount>? _cachedDailySpend;
    private volatile IReadOnlyList<DailySpendAmount>? _cachedSafeSpendLine;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly object _timerLock = new();
    private CancellationTokenSource? _timerCts;
    private bool _disposed;

    public DevModeSettings DevMode { get; }
    public RequestLogger RequestLogger { get; }

    public BudgetViewModel(
        ISettingsStore settings,
        ISecretStore secrets,
        IEncryptedStore encryptedStore,
        INetworkMonitor networkMonitor,
        IAppLifecycleService lifecycle,
        ApiService? api = null,
        Func<DateTimeOffset>? now = null,
        bool startTimerImmediately = true)
    {
        _settings = settings;
        _secrets = secrets;
        _encryptedStore = encryptedStore;
        _networkMonitor = networkMonitor;
        _lifecycle = lifecycle;
        _now = now ?? (() => DateTimeOffset.Now);
        _api = api ?? new ApiService(now: () => _now().ToUniversalTime());

#if DEBUG
        _diagnosticLoggingMode = DiagnosticLoggingMode.Full;
#else
        _diagnosticLoggingMode = DiagnosticLoggingMode.Disabled;
#endif

        DevMode = new DevModeSettings(_settings);
        DevMode.PropertyChanged += OnDevModePropertyChanged;
        RequestLogger = new RequestLogger(_encryptedStore, () => _now().ToUniversalTime());

        _endpointUrl = _settings.GetString(StorageKeys.App.EndpointUrl) ?? "";
        var storedInterval = _settings.GetInt(StorageKeys.App.UpdateIntervalMinutes) ?? 0;
        _updateIntervalMinutes = storedInterval > 0 ? storedInterval : 15;
        _displayMode = MenuBarDisplayModeExtensions.ParseDisplayMode(_settings.GetString(StorageKeys.App.DisplayMode));
        _iconStyle = MenuBarIconStyleExtensions.Load(_settings);
        _linePosition = MenuBarLinePositionExtensions.Load(_settings);
        _dailyActivityEnabled = _settings.GetBool(StorageKeys.App.DailyActivityEnabled) ?? false;
        _showRemaining = StorageKeys.LoadShowRemaining(_settings);
        _floatingWidgetEnabled = _settings.GetBool(StorageKeys.App.FloatingWidgetEnabled) ?? false;
        _floatingWidgetTopmost = _settings.GetBool(StorageKeys.App.FloatingWidgetTopmost) ?? true;
        _floatingWidgetOpacity = Math.Clamp(_settings.GetDouble(StorageKeys.App.FloatingWidgetOpacity) ?? 0.80, 0.0, 1.0);
        _floatingWidgetDockedToTaskbar = _settings.GetBool(StorageKeys.App.FloatingWidgetDockedToTaskbar) ?? false;
        _floatingWidgetTaskbarLocked = _settings.GetBool(StorageKeys.App.FloatingWidgetTaskbarLocked) ?? false;
        _taskbarWidgetLayout = TaskbarWidgetLayoutModeExtensions.Load(_settings);
        _dockedWidgetStyle = DockedWidgetVisualStyleExtensions.Load(_settings);
        _hideSystemTrayIcons = _settings.GetBool(StorageKeys.App.HideSystemTrayIcons) ?? false;
        _liteLLMEnabled = _settings.GetBool(StorageKeys.App.LiteLLMEnabled) ?? true;
        _activeProviderTab = ProviderKindExtensions.Parse(_settings.GetString(StorageKeys.App.ActiveProviderTab));
        _floatingWidgetMetrics = ParseFloatingMetrics(_settings.GetString(StorageKeys.App.FloatingWidgetMetrics));

        if (_dailyActivityEnabled && !DevMode.IsEnabled)
        {
            var cached = DailyActivityCache.Load(_encryptedStore);
            _dailyActivity = cached;
            _spendLogs = cached.Select(c => c.ToSpendLog()).Where(s => s is not null).Cast<SpendLog>().ToList();
        }

        SetupNetworkMonitor();
        if (startTimerImmediately)
        {
            StartTimer();
        }
    }

    // MARK: - Persisted Settings

    public string EndpointUrl
    {
        get => _endpointUrl;
        set
        {
            if (SetProperty(ref _endpointUrl, value))
            {
                _settings.SetString(StorageKeys.App.EndpointUrl, value);
                OnPropertyChanged(nameof(IsLiteLLMConfigured));
                OnPropertyChanged(nameof(IsLiteLLMActive));
            }
        }
    }

    public bool IsLiteLLMConfigured =>
        DevMode.IsEnabled || (!string.IsNullOrWhiteSpace(_endpointUrl) && _secrets.IsConfigured);

    public bool IsLiteLLMActive =>
        _liteLLMEnabled && IsLiteLLMConfigured;

    public void NotifyCredentialsChanged()
    {
        OnPropertyChanged(nameof(IsLiteLLMConfigured));
        OnPropertyChanged(nameof(IsLiteLLMActive));
        NotifyDisplayComputedProperties();
    }

    public int UpdateIntervalMinutes
    {
        get => _updateIntervalMinutes;
        set
        {
            if (SetProperty(ref _updateIntervalMinutes, value))
            {
                _settings.SetInt(StorageKeys.App.UpdateIntervalMinutes, value);
                OnPropertyChanged(nameof(NextRefresh));
                OnPropertyChanged(nameof(NextRefreshMinutes));
                RestartTimer();
            }
        }
    }

    public MenuBarDisplayMode DisplayMode
    {
        get => _displayMode;
        set
        {
            if (SetProperty(ref _displayMode, value))
            {
                _settings.SetString(StorageKeys.App.DisplayMode, value.ToStorageValue());
                NotifyDisplayComputedProperties();
            }
        }
    }

    public MenuBarIconStyle IconStyle
    {
        get => _iconStyle;
        set
        {
            if (SetProperty(ref _iconStyle, value))
            {
                value.Save(_settings);
            }
        }
    }

    public MenuBarLinePosition LinePosition
    {
        get => _linePosition;
        set
        {
            if (SetProperty(ref _linePosition, value))
            {
                value.Save(_settings);
            }
        }
    }

    public bool DailyActivityEnabled
    {
        get => _dailyActivityEnabled;
        set
        {
            if (SetProperty(ref _dailyActivityEnabled, value))
            {
                _settings.SetBool(StorageKeys.App.DailyActivityEnabled, value);
            }
        }
    }

    public bool ShowRemaining
    {
        get => _showRemaining;
        set
        {
            if (SetProperty(ref _showRemaining, value))
            {
                StorageKeys.SaveShowRemaining(value, _settings);
                NotifyDisplayComputedProperties();
            }
        }
    }

    public bool FloatingWidgetEnabled
    {
        get => _floatingWidgetEnabled;
        set
        {
            if (SetProperty(ref _floatingWidgetEnabled, value))
            {
                _settings.SetBool(StorageKeys.App.FloatingWidgetEnabled, value);
            }
        }
    }

    public bool FloatingWidgetTopmost
    {
        get => _floatingWidgetTopmost;
        set
        {
            if (SetProperty(ref _floatingWidgetTopmost, value))
            {
                _settings.SetBool(StorageKeys.App.FloatingWidgetTopmost, value);
            }
        }
    }

    public double FloatingWidgetOpacity
    {
        get => _floatingWidgetOpacity;
        set
        {
            var clamped = Math.Clamp(value, 0.0, 1.0);
            if (SetProperty(ref _floatingWidgetOpacity, clamped))
            {
                _settings.SetDouble(StorageKeys.App.FloatingWidgetOpacity, clamped);
            }
        }
    }

    public bool FloatingWidgetDockedToTaskbar
    {
        get => _floatingWidgetDockedToTaskbar;
        set
        {
            if (SetProperty(ref _floatingWidgetDockedToTaskbar, value))
            {
                _settings.SetBool(StorageKeys.App.FloatingWidgetDockedToTaskbar, value);
                if (value && !_floatingWidgetEnabled)
                {
                    FloatingWidgetEnabled = true;
                }
            }
        }
    }

    public bool FloatingWidgetTaskbarLocked
    {
        get => _floatingWidgetTaskbarLocked;
        set
        {
            if (SetProperty(ref _floatingWidgetTaskbarLocked, value))
            {
                _settings.SetBool(StorageKeys.App.FloatingWidgetTaskbarLocked, value);
            }
        }
    }

    public TaskbarWidgetLayoutMode TaskbarWidgetLayout
    {
        get => _taskbarWidgetLayout;
        set
        {
            if (SetProperty(ref _taskbarWidgetLayout, value))
            {
                value.Save(_settings);
            }
        }
    }

    public DockedWidgetVisualStyle DockedWidgetStyle
    {
        get => _dockedWidgetStyle;
        set
        {
            if (SetProperty(ref _dockedWidgetStyle, value))
            {
                value.Save(_settings);
            }
        }
    }

    public bool HideSystemTrayIcons
    {
        get => _hideSystemTrayIcons;
        set
        {
            if (SetProperty(ref _hideSystemTrayIcons, value))
            {
                _settings.SetBool(StorageKeys.App.HideSystemTrayIcons, value);
                OnPropertyChanged(nameof(ShowProviderTrayIcons));
            }
        }
    }

    public bool ShowProviderTrayIcons
    {
        get => !_hideSystemTrayIcons;
        set => HideSystemTrayIcons = !value;
    }

    public event Action? TaskbarAutoPositionRequested;

    public void RequestTaskbarAutoPosition() => TaskbarAutoPositionRequested?.Invoke();

    public bool LiteLLMEnabled
    {
        get => _liteLLMEnabled;
        set
        {
            if (SetProperty(ref _liteLLMEnabled, value))
            {
                _settings.SetBool(StorageKeys.App.LiteLLMEnabled, value);
                if (!value)
                {
                    ClearNotConfigured();
                }
                OnPropertyChanged(nameof(IsLiteLLMActive));
                NotifyDisplayComputedProperties();
            }
        }
    }

    public ProviderKind ActiveProviderTab
    {
        get => _activeProviderTab;
        set
        {
            if (SetProperty(ref _activeProviderTab, value))
            {
                _settings.SetString(StorageKeys.App.ActiveProviderTab, value.ToStorageValue());
            }
        }
    }

    public IReadOnlySet<string> FloatingWidgetMetrics => _floatingWidgetMetrics;

    public void SetFloatingWidgetMetricEnabled(string metricKey, bool enabled)
    {
        var updated = new HashSet<string>(_floatingWidgetMetrics, StringComparer.OrdinalIgnoreCase);
        if (enabled)
        {
            updated.Add(metricKey);
        }
        else
        {
            updated.Remove(metricKey);
        }

        _floatingWidgetMetrics = updated;
        _settings.SetString(StorageKeys.App.FloatingWidgetMetrics, string.Join(",", updated.OrderBy(k => k, StringComparer.Ordinal)));
        OnPropertyChanged(nameof(FloatingWidgetMetrics));
    }

    public void AttachSecondaryRefresh(Func<CancellationToken, Task> refreshCallback)
    {
        _secondaryRefreshCallback = refreshCallback;
    }

    public async Task RefreshAllAsync(CancellationToken cancellationToken = default)
    {
        var tasks = new List<Task> { RefreshAsync(cancellationToken) };
        if (_secondaryRefreshCallback is not null)
        {
            tasks.Add(_secondaryRefreshCallback(cancellationToken));
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    public FloatingWidgetRow? GetLiteLLMFloatingRow()
    {
        if (!IsLiteLLMActive || !_floatingWidgetMetrics.Contains(FloatingMetricKeys.LiteLLM))
        {
            return null;
        }

        var tray = TrayDisplayState;
        return new FloatingWidgetRow(
            MetricKey: FloatingMetricKeys.LiteLLM,
            ShortLabel: FloatingMetricKeys.ShortLabel(FloatingMetricKeys.LiteLLM),
            DisplayText: MenuBarText,
            Progress: BudgetPercentage,
            PacingStatus: PacingStatus,
            IsError: tray.IsError,
            HasProgress: tray.HasProgress,
            Provider: ProviderKind.LiteLLM);
    }

    private static IReadOnlySet<string> ParseFloatingMetrics(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new HashSet<string>(
                [FloatingMetricKeys.LiteLLM, FloatingMetricKeys.Gemini5h, FloatingMetricKeys.GeminiWeekly],
                StringComparer.OrdinalIgnoreCase);
        }

        var items = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new HashSet<string>(items, StringComparer.OrdinalIgnoreCase);
    }

    // MARK: - State

    public BudgetInfo? BudgetInfo
    {
        get => _budgetInfo;
        private set
        {
            if (SetProperty(ref _budgetInfo, value))
            {
                _cachedSafeSpendLine = null;
                NotifyDisplayComputedProperties();
            }
        }
    }

    public BudgetInfo? SharedTeamBudget
    {
        get => _sharedTeamBudget;
        private set
        {
            if (SetProperty(ref _sharedTeamBudget, value))
            {
                OnPropertyChanged(nameof(MenuBarTooltipBody));
                OnPropertyChanged(nameof(MenuBarTooltip));
                OnPropertyChanged(nameof(SharedTeamBudgetText));
            }
        }
    }

    public IReadOnlyList<SpendLog> SpendLogs
    {
        get => _spendLogs;
        private set
        {
            if (SetProperty(ref _spendLogs, value))
            {
                _cachedDailySpend = null;
                _cachedSafeSpendLine = null;
                OnPropertyChanged(nameof(DailySpend));
                OnPropertyChanged(nameof(SafeSpendLine));
            }
        }
    }

    public IReadOnlyList<DailySpendData> DailyActivity
    {
        get => _dailyActivity;
        private set
        {
            if (SetProperty(ref _dailyActivity, value))
            {
                OnPropertyChanged(nameof(AvailableModelGroups));
                OnPropertyChanged(nameof(HasDailyActivity));
            }
        }
    }

    public bool HasDailyActivity => _dailyActivity.Count > 0;

    public AppLoadState AppState
    {
        get => _appState;
        private set
        {
            if (SetProperty(ref _appState, value))
            {
                NotifyDisplayComputedProperties();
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
                OnPropertyChanged(nameof(NextRefresh));
                OnPropertyChanged(nameof(NextRefreshMinutes));
            }
        }
    }

    public PacingInfo? PacingInfo
    {
        get => _pacingInfo;
        private set
        {
            if (SetProperty(ref _pacingInfo, value))
            {
                NotifyDisplayComputedProperties();
            }
        }
    }

    // MARK: - Computed Properties

    public DateTimeOffset? NextRefresh =>
        LastUpdated?.AddMinutes(UpdateIntervalMinutes);

    public string UsageLabel =>
        BudgetInfo?.ShowsRemaining(ShowRemaining) == true ? "Remaining" : "Used";

    public string? SharedTeamBudgetText => BudgetInfo.SharedTeamBudgetText(SharedTeamBudget);

    public PacingStatus PacingStatus => AppState switch
    {
        AppLoadState.AuthError or AppLoadState.NetworkError or AppLoadState.Offline or
        AppLoadState.InvalidData or AppLoadState.NoBudget or AppLoadState.RateLimited or
        AppLoadState.UnknownError or AppLoadState.NotConfigured => PacingStatus.Unknown,
        _ => PacingInfo?.Status ?? PacingStatus.Unknown
    };

    public string PacingBarHexColor => PacingStatus.HexColor();

    public string MenuBarText
    {
        get
        {
            if (AppState == AppLoadState.Offline && BudgetInfo is null) return "...";
            if (BudgetInfo is null) return "$--";
            return BudgetInfo.UsageText(DisplayMode, ShowRemaining);
        }
    }

    public const string AppTitle = "LLM Budget Tracker";

    public double BudgetPercentage =>
        BudgetInfo?.FillFraction(ShowRemaining) ?? 0;

    public TrayDisplayState TrayDisplayState =>
        TrayDisplayState.Build(AppState, BudgetInfo, DisplayMode, ShowRemaining, PacingStatus);

    public string MenuBarTooltipTitle => AppTitle;

    public string MenuBarTooltipBody
    {
        get
        {
            switch (AppState)
            {
                case AppLoadState.NotConfigured:
                    return "Not configured\nOpen Settings to connect.";
                case AppLoadState.AuthError:
                    return "Authentication failed\nCheck your API key in Settings.";
                case AppLoadState.RateLimited:
                    return $"Rate limited\n{RateLimitMessage}";
                case AppLoadState.NetworkError:
                    return "Server unreachable\nCheck your Proxy URL and network.";
                case AppLoadState.Offline:
                    return "Waiting for connection…\nWill refresh automatically once you're back online.";
                case AppLoadState.InvalidData:
                    return "Invalid response data\nCheck your LiteLLM proxy.";
                case AppLoadState.NoBudget:
                {
                    var shared = BudgetInfo.SharedTeamBudgetText(SharedTeamBudget);
                    return shared is null
                        ? $"Used: {MenuBarText}\nNo budget limit configured."
                        : $"Used: {MenuBarText}\nNo personal limit.\n{shared}";
                }
                case AppLoadState.UnknownError:
                    return "Unknown error\nTry refreshing.";
            }

            if (BudgetInfo is null)
            {
                return "Status: Unknown";
            }

            var spend = BudgetInfo.Spend;
            var maxBudget = BudgetInfo.MaxBudget ?? 0;
            var remaining = BudgetInfo.HasBudgetLimit ? BudgetInfo.RemainingBudget : 0;
            var daysRemaining = PacingInfo?.DaysRemaining ?? 0;
            var projected = PacingInfo?.PredictedTotal ?? 0;

            var lines = new List<string>
            {
                $"Used: ${spend.ToString("F2", CultureInfo.InvariantCulture)} of ${maxBudget.ToString("F2", CultureInfo.InvariantCulture)}",
                $"Remaining: ${remaining.ToString("F2", CultureInfo.InvariantCulture)}",
                $"Reset in: {daysRemaining} day{(daysRemaining == 1 ? "" : "s")}",
                $"Status: {PacingStatus.Label()}",
                $"Projected by reset: ${projected.ToString("F2", CultureInfo.InvariantCulture)}"
            };
            if (BudgetInfo.TemporaryIncrease is not null)
            {
                lines.Add(BudgetInfo.TemporaryIncrease.TooltipText);
            }

            return string.Join("\n", lines);
        }
    }

    public string MenuBarTooltip => $"{MenuBarTooltipTitle}\n{MenuBarTooltipBody}";

    /// <summary>
    /// Compact single-line fallback tooltip suitable for Windows NotifyIcon (max 127 chars).
    /// </summary>
    public string TrayTooltip
    {
        get
        {
            var raw = AppState switch
            {
                AppLoadState.NotConfigured => $"{AppTitle} — Not configured",
                AppLoadState.AuthError => $"{AppTitle} — Auth error",
                AppLoadState.RateLimited => $"{AppTitle} — Rate limited",
                AppLoadState.NetworkError => $"{AppTitle} — Server unreachable",
                AppLoadState.Offline => $"{AppTitle} — Waiting for connection",
                AppLoadState.InvalidData => $"{AppTitle} — Invalid response",
                AppLoadState.NoBudget => $"{AppTitle} — Used {MenuBarText} (No limit)",
                AppLoadState.UnknownError => $"{AppTitle} — Error",
                _ when BudgetInfo is not null =>
                    $"{AppTitle} — {UsageLabel}: {MenuBarText} • {PacingStatus.Label()}",
                _ => AppTitle
            };

            return raw.Length <= 127 ? raw : raw[..127];
        }
    }

    public IReadOnlyList<DailySpendAmount> DailySpend
    {
        get
        {
            var cached = _cachedDailySpend;
            if (cached is not null) return cached;
            var logs = SpendLogs;
            var grouped = logs
                .GroupBy(l => l.StartTime.ToLocalTime().Date)
                .OrderBy(g => g.Key)
                .Select(g => new DailySpendAmount(
                    new DateTimeOffset(g.Key, TimeZoneInfo.Local.GetUtcOffset(g.Key)),
                    g.Sum(l => l.Spend)))
                .ToList();
            _cachedDailySpend = grouped;
            return grouped;
        }
    }

    public DateTimeOffset? CurrentPeriodStart =>
        BudgetInfo is null ? null : BudgetPeriod.PeriodStart(BudgetInfo, TimeZoneInfo.Local);

    public IReadOnlyList<DailySpendAmount> SafeSpendLine
    {
        get
        {
            var cached = _cachedSafeSpendLine;
            if (cached is not null) return cached;
            var computed = BudgetPeriod.SafeSpendLine(
                BudgetInfo,
                DailySpend,
                CurrentPeriodStart,
                _now(),
                TimeZoneInfo.Local);
            _cachedSafeSpendLine = computed;
            return computed;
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

    public int? NextRefreshMinutes
    {
        get
        {
            if (NextRefresh is null) return null;
            var seconds = (int)(NextRefresh.Value - _now()).TotalSeconds;
            if (seconds <= 0) return null;
            return Math.Max(1, seconds / 60);
        }
    }

    public IReadOnlyList<string> AvailableModelGroups
    {
        get
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in DailyActivity)
            {
                var perModel = entry.Breakdown?.PerModel;
                if (perModel is null) continue;
                foreach (var key in perModel.Keys)
                {
                    seen.Add(key);
                }
            }

            return seen.OrderBy(k => k, StringComparer.Ordinal).ToList();
        }
    }

    public SpendMetrics MetricsFor(DailySpendData entry, string? model) =>
        model is null
            ? entry.Metrics
            : entry.Breakdown?.PerModel.TryGetValue(model, out var group) == true
                ? group.Metrics
                : new SpendMetrics();

    public IReadOnlyList<(string Model, double Spend)> ModelGroupSpendTotals(ModelRange range)
    {
        var dates = range.DateRange(_now(), TimeZoneInfo.Local);
        var totals = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var entry in DailyActivity)
        {
            if (!dates.Contains(entry.Date)) continue;
            var perModel = entry.Breakdown?.PerModel;
            if (perModel is null) continue;
            foreach (var (name, group) in perModel)
            {
                totals[name] = totals.GetValueOrDefault(name) + group.Metrics.Spend;
            }
        }

        return totals
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => (kv.Key, kv.Value))
            .ToList();
    }

    // MARK: - Actions

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (!LiteLLMEnabled)
        {
            ClearNotConfigured();
            return;
        }

        if (DevMode.IsEnabled)
        {
            AppState = BudgetInfo is null ? AppLoadState.Loading : AppLoadState.Refreshing;
            IsLoading = true;
            InjectDevData();
            IsLoading = false;
            AppState = DevMode.HasMaxBudget ? AppLoadState.Loaded : AppLoadState.NoBudget;
            return;
        }

        if (string.IsNullOrEmpty(EndpointUrl))
        {
            ClearNotConfigured();
            return;
        }

        string apiKey;
        try
        {
            apiKey = _secrets.Load();
            if (string.IsNullOrEmpty(apiKey))
            {
                ClearNotConfigured();
                return;
            }
        }
        catch
        {
            ClearNotConfigured();
            return;
        }

        if (_rateLimitedUntil is not null && _rateLimitedUntil.Value > _now())
        {
            AppState = AppLoadState.RateLimited;
            ErrorMessage = RateLimitMessage;
            return;
        }

        if (!_refreshGate.Wait(0)) return;

        AppState = InProgressState();
        IsLoading = true;
        ErrorMessage = null;

        try
        {
            var result = await WithRetryAsync(
                () => _api.FetchResolvedBudgetInfoAsync(EndpointUrl, apiKey, cancellationToken),
                cancellationToken).ConfigureAwait(false);

            await HandleBudgetSuccessAsync(result, apiKey, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            HandleRefreshError(ex);
        }
        finally
        {
            IsLoading = false;
            _refreshGate.Release();
        }
    }

    public async Task SetDailyActivityEnabledAsync(bool enabled)
    {
        if (DailyActivityEnabled == enabled) return;
        DailyActivityEnabled = enabled;
        if (!enabled)
        {
            ClearDailyActivityData();
            return;
        }

        await RefreshAsync().ConfigureAwait(false);
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(
        string url,
        string apiKey,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(apiKey))
        {
            return ConnectionTestResult.InvalidUrl;
        }

        string normalizedUrl;
        try
        {
            normalizedUrl = EndpointSecurity.NormalizedBaseUrlString(url);
        }
        catch
        {
            return ConnectionTestResult.InvalidUrl;
        }

        try
        {
            _ = await _api.FetchResolvedBudgetInfoAsync(normalizedUrl, apiKey, cancellationToken).ConfigureAwait(false);
            return ConnectionTestResult.Connected;
        }
        catch (ApiException ex)
        {
            return ex.Kind == ApiErrorKind.InvalidUrl
                ? ConnectionTestResult.InvalidUrl
                : ex.IsAuthFailure
                    ? ConnectionTestResult.AuthFailed
                    : ConnectionTestResult.ServerUnreachable;
        }
        catch (HttpRequestException)
        {
            return ConnectionTestResult.ServerUnreachable;
        }
        catch (TimeoutException)
        {
            return ConnectionTestResult.ServerUnreachable;
        }
        catch
        {
            return ConnectionTestResult.TestFailed;
        }
    }

    public void ResetToInitialState()
    {
        RequestLogger.Clear();
        DailyActivityCache.Clear(_encryptedStore);
        AntigravitySnapshotCache.Clear(_encryptedStore);
        _settings.RemoveAll();
        _secrets.Delete();
        _lifecycle.Relaunch();
    }

    public void ClearDailyActivityData()
    {
        SpendLogs = [];
        DailyActivity = [];
        DailyActivityCache.Clear(_encryptedStore);
    }

    public static IReadOnlyList<ApiRequestLog.ExtractedField> TemporaryIncreaseFields(BudgetInfo info)
    {
        var increase = info.TemporaryIncrease;
        return
        [
            new ApiRequestLog.ExtractedField(
                "temp_budget_increase",
                increase is not null ? $"${increase.Amount.ToString("F2", CultureInfo.InvariantCulture)}" : "nil"),
            new ApiRequestLog.ExtractedField(
                "temp_budget_expiry",
                increase is not null ? increase.ExpiresAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) : "nil")
        ];
    }

    // MARK: - Connectivity & Scheduling

    public AppLoadState InProgressState()
    {
        if (!_networkMonitor.IsConnected) return AppLoadState.Offline;
        return BudgetInfo is null ? AppLoadState.Loading : AppLoadState.Refreshing;
    }

    private bool IsInErrorState => AppState is AppLoadState.Offline or AppLoadState.NetworkError or AppLoadState.UnknownError;

    public void StartTimer()
    {
        CancellationTokenSource cts;
        lock (_timerLock)
        {
            if (_disposed) return;
            _timerCts?.Cancel();
            cts = new CancellationTokenSource();
            _timerCts = cts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await RefreshAllAsync(cts.Token).ConfigureAwait(false);
                var consecutiveFailures = 0;
                while (!cts.Token.IsCancellationRequested)
                {
                    int seconds;
                    if (LiteLLMEnabled && IsInErrorState)
                    {
                        consecutiveFailures++;
                        seconds = RefreshBackoff.DelaySeconds(consecutiveFailures, UpdateIntervalMinutes * 60);
                    }
                    else
                    {
                        consecutiveFailures = 0;
                        seconds = Math.Max(60, UpdateIntervalMinutes * 60);
                    }

                    await Task.Delay(TimeSpan.FromSeconds(seconds), cts.Token).ConfigureAwait(false);
                    if (cts.Token.IsCancellationRequested) break;
                    await RefreshAllAsync(cts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                lock (_timerLock)
                {
                    if (ReferenceEquals(_timerCts, cts))
                    {
                        _timerCts = null;
                    }
                }

                cts.Dispose();
            }
        });
    }

    public void RestartTimer() => StartTimer();

    public void EnterOfflineStateIfNeeded()
    {
        if (AppState is AppLoadState.NotConfigured or AppLoadState.AuthError or AppLoadState.RateLimited)
        {
            return;
        }

        AppState = AppLoadState.Offline;
    }

    private void SetupNetworkMonitor()
    {
        _networkMonitor.BecameReachable += OnBecameReachable;
        _networkMonitor.BecameUnreachable += OnBecameUnreachable;
    }

    private void OnBecameReachable()
    {
        if (AppState is AppLoadState.Offline or AppLoadState.NetworkError or AppLoadState.UnknownError ||
            LastUpdated is null || _secondaryRefreshCallback is not null)
        {
            _ = RefreshAllAsync();
        }
    }

    private void OnBecameUnreachable() => EnterOfflineStateIfNeeded();

    // MARK: - Private Helpers

    private string RateLimitMessage =>
        _rateLimitedUntil is not null && _rateLimitedUntil.Value > _now()
            ? $"Pausing until {_rateLimitedUntil.Value.ToLocalTime().ToString("t", CultureInfo.CurrentCulture)}."
            : "Too many requests. Try again shortly.";

    private void ClearNotConfigured()
    {
        BudgetInfo = null;
        SharedTeamBudget = null;
        SpendLogs = [];
        DailyActivity = [];
        PacingInfo = null;
        AppState = AppLoadState.NotConfigured;
        IsLoading = false;
    }

    private async Task HandleBudgetSuccessAsync(
        BudgetFetchResult result,
        string apiKey,
        CancellationToken cancellationToken)
    {
        var info = result.Info;
        _rateLimitedUntil = null;

        LogApiRequest(
            endpoint: "/key/info",
            queryParams: null,
            statusCode: result.KeyInfo.StatusCode,
            responseBody: result.KeyInfo.RawJson,
            errorMessage: null,
            extractedFields:
            [
                new ApiRequestLog.ExtractedField("team_id", result.KeyInfo.TeamId ?? "nil"),
                new ApiRequestLog.ExtractedField("limits_found", string.IsNullOrEmpty(result.LimitSources) ? "none" : result.LimitSources)
            ]);

        LogApiRequest(
            endpoint: result.Endpoint,
            queryParams: null,
            statusCode: result.StatusCode,
            responseBody: result.RawJson,
            errorMessage: null,
            extractedFields: BudgetInfoFields(info));

        BudgetInfo = info;
        SharedTeamBudget = result.SharedTeamBudget;

        if (DailyActivityEnabled)
        {
            await FetchLogsAsync(apiKey, info, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            ClearDailyActivityData();
        }

        PacingInfo = PacingInfo.Make(info, _now(), TimeZoneInfo.Local);
        LastUpdated = _now();
        AppState = info.HasBudgetLimit ? AppLoadState.Loaded : AppLoadState.NoBudget;
        ErrorMessage = null;
    }

    private void HandleRefreshError(Exception error)
    {
        var apiError = error as ApiException;
        LogApiRequest(
            endpoint: "/v2/user/info",
            queryParams: null,
            statusCode: apiError?.StatusCode,
            responseBody: "",
            errorMessage: error.Message,
            extractedFields: []);

        if (apiError is not null)
        {
            if (apiError.IsAuthFailure)
            {
                AppState = AppLoadState.AuthError;
            }
            else if (apiError.IsRateLimited)
            {
                _rateLimitedUntil = _now().AddMinutes(5);
                AppState = AppLoadState.RateLimited;
                ErrorMessage = RateLimitMessage;
                return;
            }
            else
            {
                AppState = AppLoadState.NetworkError;
            }
        }
        else if (error is HttpRequestException or TimeoutException)
        {
            AppState = _networkMonitor.IsConnected ? AppLoadState.NetworkError : AppLoadState.Offline;
        }
        else if (error is System.Text.Json.JsonException)
        {
            AppState = AppLoadState.InvalidData;
        }
        else
        {
            AppState = AppLoadState.UnknownError;
        }

        ErrorMessage = error.Message;
    }

    private void InjectDevData()
    {
        var totalDays = Math.Max(DevMode.TotalDays, 1);
        var now = _now();
        var nextMonth = new DateTime(now.Year, now.Month, 1).AddMonths(1);
        var resetAt = new DateTimeOffset(nextMonth, TimeZoneInfo.Local.GetUtcOffset(nextMonth));

        var fakeBudgetInfo = new BudgetInfo(
            UserId: "dev-mode",
            Spend: DevMode.Spend,
            MaxBudget: DevMode.HasMaxBudget ? DevMode.MaxBudget : null,
            BudgetDuration: DevMode.HasReset ? $"{totalDays}d" : null,
            BudgetResetAt: DevMode.HasReset ? resetAt : null,
            UserEmail: "dev@test.local");

        BudgetInfo = fakeBudgetInfo;
        SharedTeamBudget = null;

        if (DailyActivityEnabled)
        {
            var billingStart = new DateTime(now.Year, now.Month, 1);
            var actualDaysPassed = Math.Max(1, (int)(now.Date - billingStart).TotalDays + 1);
            var totalChartDays = Math.Max(28, actualDaysPassed);
            var scaledSpend = DevMode.Spend / actualDaysPassed * totalChartDays;
            var generated = FakeDailyActivity.Generate(totalChartDays, scaledSpend, now.ToUniversalTime());
            DailyActivity = generated;
            SpendLogs = generated.Select(d => d.ToSpendLog()).Where(s => s is not null).Cast<SpendLog>().ToList();
        }
        else
        {
            ClearDailyActivityData();
        }

        PacingInfo = PacingInfo.Make(fakeBudgetInfo, now, TimeZoneInfo.Local);
        LastUpdated = now;
        ErrorMessage = null;
    }

    private async Task FetchLogsAsync(string apiKey, BudgetInfo info, CancellationToken cancellationToken)
    {
        if (!info.CanLoadDailyActivity)
        {
            ClearDailyActivityData();
            return;
        }

        var today = DailyActivityDateHelpers.DailyActivityEndDate(_now(), TimeZoneInfo.Local);
        var cache = DailyActivityCache.Load(_encryptedStore, info.UserId);
        var startDate = DailyActivityCache.FetchStartDate(today, cache);

        var queryParams = new Dictionary<string, string>
        {
            ["user_id"] = info.UserId,
            ["start_date"] = DayKeyFormatter.FormatUtc(startDate),
            ["end_date"] = DayKeyFormatter.FormatUtc(today),
            ["page"] = "1",
            ["page_size"] = "1000"
        };

        try
        {
            var activity = await WithRetryAsync(
                () => _api.FetchDailyActivityAsync(EndpointUrl, apiKey, info.UserId, startDate, today, cancellationToken),
                cancellationToken).ConfigureAwait(false);

            var merged = DailyActivityCache.Merge(cache, activity.Value, startDate, today);
            DailyActivityCache.Save(_encryptedStore, merged, info.UserId);
            DailyActivity = merged;
            SpendLogs = merged.Select(d => d.ToSpendLog()).Where(s => s is not null).Cast<SpendLog>().ToList();

            LogApiRequest(
                endpoint: "/user/daily/activity",
                queryParams: queryParams,
                statusCode: activity.StatusCode,
                responseBody: activity.RawJson,
                errorMessage: null,
                extractedFields: SpendLogsFields(SpendLogs));
        }
        catch (Exception ex)
        {
            LogApiRequest(
                endpoint: "/user/daily/activity",
                queryParams: queryParams,
                statusCode: (ex as ApiException)?.StatusCode,
                responseBody: "",
                errorMessage: ex.Message,
                extractedFields: []);

            if (DailyActivity.Count == 0)
            {
                SpendLogs = [];
                DailyActivity = [];
            }
        }
    }

    private static async Task<T> WithRetryAsync<T>(
        Func<Task<T>> operation,
        CancellationToken cancellationToken,
        int attempts = 3)
    {
        Exception lastError = new HttpRequestException("Unknown error");
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await operation().ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (ApiException ex)
            {
                if (ex.IsRateLimited || ex.StatusCode is >= 400 and < 500)
                {
                    throw;
                }

                lastError = ex;
            }
            catch (Exception ex)
            {
                lastError = ex;
            }

            if (attempt < attempts - 1)
            {
                var delay = (lastError as ApiException)?.IsRateLimited == true
                    ? TimeSpan.FromSeconds(30)
                    : TimeSpan.FromSeconds(2);
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }

        throw lastError;
    }

    private void LogApiRequest(
        string endpoint,
        Dictionary<string, string>? queryParams,
        int? statusCode,
        string responseBody,
        string? errorMessage,
        IReadOnlyList<ApiRequestLog.ExtractedField> extractedFields)
    {
        if (_diagnosticLoggingMode != DiagnosticLoggingMode.Full) return;

        var baseUrl = EndpointUrl.TrimEnd('/');
        RequestLogger.Add(new ApiRequestLog(
            Id: Guid.NewGuid(),
            Timestamp: _now().ToUniversalTime(),
            Endpoint: endpoint,
            RequestUrl: baseUrl + endpoint,
            RequestMethod: "GET",
            RequestHeaders: new Dictionary<string, string> { ["x-litellm-api-key"] = "[REDACTED]" },
            RequestQueryParams: queryParams is null ? new Dictionary<string, string>() : SanitizeQueryParams(queryParams),
            StatusCode: statusCode,
            ResponseBody: responseBody,
            ErrorMessage: errorMessage,
            ExtractedFields: extractedFields));
    }

    private static IReadOnlyList<ApiRequestLog.ExtractedField> BudgetInfoFields(BudgetInfo info)
    {
        var fields = new List<ApiRequestLog.ExtractedField>
        {
            new("user_id", MaskIdentifier(info.UserId)),
            new("spend", $"${info.Spend.ToString("F4", CultureInfo.InvariantCulture)}"),
            new("max_budget", info.MaxBudget is not null ? $"${info.MaxBudget.Value.ToString("F2", CultureInfo.InvariantCulture)}" : "nil"),
            new("budget_duration", info.BudgetDuration ?? "nil"),
            new("budget_reset_at", info.BudgetResetAt is not null ? info.BudgetResetAt.Value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) : "nil"),
            new("user_email", info.UserEmail is null ? "nil" : "[REDACTED]")
        };
        fields.AddRange(TemporaryIncreaseFields(info));
        return fields;
    }

    private static IReadOnlyList<ApiRequestLog.ExtractedField> SpendLogsFields(IReadOnlyList<SpendLog> logs)
    {
        var total = logs.Sum(l => l.Spend);
        var models = string.Join(", ", logs.Where(l => !string.IsNullOrEmpty(l.Model)).Select(l => l.Model!).Distinct().OrderBy(m => m, StringComparer.Ordinal));
        var fields = new List<ApiRequestLog.ExtractedField>
        {
            new("log_count", logs.Count.ToString(CultureInfo.InvariantCulture)),
            new("total_spend", $"${total.ToString("F4", CultureInfo.InvariantCulture)}")
        };

        if (logs.Count > 0)
        {
            var earliest = logs.Min(l => l.StartTime);
            var latest = logs.Max(l => l.StartTime);
            fields.Add(new("date_range", $"{DayKeyFormatter.FormatUtc(earliest)} – {DayKeyFormatter.FormatUtc(latest)}"));
        }

        if (!string.IsNullOrEmpty(models))
        {
            fields.Add(new("models", models));
        }

        return fields;
    }

    private static Dictionary<string, string> SanitizeQueryParams(Dictionary<string, string> input)
    {
        var copy = new Dictionary<string, string>(input);
        if (copy.TryGetValue("user_id", out var uid))
        {
            copy["user_id"] = MaskIdentifier(uid);
        }

        return copy;
    }

    private static string MaskIdentifier(string value) =>
        value.Length > 4 ? $"{value[..2]}…{value[^2..]}" : "[REDACTED]";

    private void NotifyDisplayComputedProperties()
    {
        OnPropertyChanged(nameof(UsageLabel));
        OnPropertyChanged(nameof(PacingStatus));
        OnPropertyChanged(nameof(PacingBarHexColor));
        OnPropertyChanged(nameof(MenuBarText));
        OnPropertyChanged(nameof(BudgetPercentage));
        OnPropertyChanged(nameof(TrayDisplayState));
        OnPropertyChanged(nameof(MenuBarTooltipBody));
        OnPropertyChanged(nameof(MenuBarTooltip));
        OnPropertyChanged(nameof(TrayTooltip));
        OnPropertyChanged(nameof(CurrentPeriodStart));
        OnPropertyChanged(nameof(SafeSpendLine));
    }

    private void OnDevModePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DevModeSettings.IsEnabled))
        {
            OnPropertyChanged(nameof(IsLiteLLMConfigured));
            OnPropertyChanged(nameof(IsLiteLLMActive));
            NotifyDisplayComputedProperties();
        }
    }

    public void Dispose()
    {
        lock (_timerLock)
        {
            if (_disposed) return;
            _disposed = true;
            _timerCts?.Cancel();
            _timerCts = null;
        }

        DevMode.PropertyChanged -= OnDevModePropertyChanged;
        _networkMonitor.BecameReachable -= OnBecameReachable;
        _networkMonitor.BecameUnreachable -= OnBecameUnreachable;
        RequestLogger.Dispose();
        _api.Dispose();
    }
}
