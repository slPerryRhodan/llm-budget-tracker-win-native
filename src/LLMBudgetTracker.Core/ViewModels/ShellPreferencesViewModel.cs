using CommunityToolkit.Mvvm.ComponentModel;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;

namespace LLMBudgetTracker.Core.ViewModels;

/// <summary>
/// App-wide shell, tray, floating/docked widget, and provider-tab preferences shared across
/// LiteLLM and Antigravity providers.
/// </summary>
public sealed class ShellPreferencesViewModel : ObservableObject
{
    private readonly ISettingsStore _settings;

    private MenuBarDisplayMode _displayMode;
    private MenuBarIconStyle _iconStyle;
    private MenuBarLinePosition _linePosition;
    private bool _showRemaining;
    private bool _floatingWidgetEnabled;
    private bool _floatingWidgetTopmost;
    private double _floatingWidgetOpacity;
    private bool _floatingWidgetDockedToTaskbar;
    private bool _floatingWidgetTaskbarLocked;
    private FloatingWidgetLayoutMode _floatingWidgetLayout;
    private DockedWidgetVisualStyle _floatingWidgetStyle;
    private TaskbarWidgetLayoutMode _taskbarWidgetLayout;
    private DockedWidgetVisualStyle _dockedWidgetStyle;
    private ProviderKind _activeProviderTab;
    private IReadOnlySet<string> _floatingWidgetMetrics;

    public ShellPreferencesViewModel(ISettingsStore settings)
    {
        _settings = settings;
        _displayMode = MenuBarDisplayModeExtensions.ParseDisplayMode(_settings.GetString(StorageKeys.App.DisplayMode));
        _iconStyle = MenuBarIconStyleExtensions.Load(_settings);
        _linePosition = MenuBarLinePositionExtensions.Load(_settings);
        _showRemaining = StorageKeys.LoadShowRemaining(_settings);
        _floatingWidgetEnabled = _settings.GetBool(StorageKeys.App.FloatingWidgetEnabled) ?? false;
        _floatingWidgetTopmost = _settings.GetBool(StorageKeys.App.FloatingWidgetTopmost) ?? true;
        _floatingWidgetOpacity = Math.Clamp(_settings.GetDouble(StorageKeys.App.FloatingWidgetOpacity) ?? 0.80, 0.0, 1.0);
        _floatingWidgetDockedToTaskbar = _settings.GetBool(StorageKeys.App.FloatingWidgetDockedToTaskbar) ?? false;
        _floatingWidgetTaskbarLocked = _settings.GetBool(StorageKeys.App.FloatingWidgetTaskbarLocked) ?? false;
        _floatingWidgetLayout = FloatingWidgetLayoutModeExtensions.Load(_settings);
        _floatingWidgetStyle = DockedWidgetVisualStyleExtensions.LoadFloating(_settings);
        _taskbarWidgetLayout = TaskbarWidgetLayoutModeExtensions.Load(_settings);
        _dockedWidgetStyle = DockedWidgetVisualStyleExtensions.Load(_settings);
        _activeProviderTab = ProviderKindExtensions.Parse(_settings.GetString(StorageKeys.App.ActiveProviderTab));
        _floatingWidgetMetrics = ParseFloatingMetrics(_settings.GetString(StorageKeys.App.FloatingWidgetMetrics));
    }

    public event Action? TaskbarAutoPositionRequested;

    public void RequestTaskbarAutoPosition() => TaskbarAutoPositionRequested?.Invoke();

    public MenuBarDisplayMode DisplayMode
    {
        get => _displayMode;
        set
        {
            if (SetProperty(ref _displayMode, value))
            {
                _settings.SetString(StorageKeys.App.DisplayMode, value.ToStorageValue());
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

    public bool ShowRemaining
    {
        get => _showRemaining;
        set
        {
            if (SetProperty(ref _showRemaining, value))
            {
                StorageKeys.SaveShowRemaining(value, _settings);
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

    public FloatingWidgetLayoutMode FloatingWidgetLayout
    {
        get => _floatingWidgetLayout;
        set
        {
            if (SetProperty(ref _floatingWidgetLayout, value))
            {
                value.Save(_settings);
            }
        }
    }

    public DockedWidgetVisualStyle FloatingWidgetStyle
    {
        get => _floatingWidgetStyle;
        set
        {
            if (SetProperty(ref _floatingWidgetStyle, value))
            {
                value.SaveFloating(_settings);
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
}
