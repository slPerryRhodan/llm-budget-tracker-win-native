using CommunityToolkit.Mvvm.ComponentModel;
using LLMBudgetTracker.Core.Services;

namespace LLMBudgetTracker.Core.Models;

public sealed partial class DevModeSettings : ObservableObject
{
    private readonly ISettingsStore _settings;

    private bool _isEnabled;
    private double _spend;
    private bool _hasMaxBudget;
    private double _maxBudget;
    private bool _hasReset;
    private int _daysRemaining;
    private int _totalDays;
    private double _agGemini5hRemainingPct;
    private double _agGeminiWeeklyRemainingPct;
    private double _agThirdParty5hRemainingPct;
    private double _agThirdPartyWeeklyRemainingPct;
    private double _agGemini5hResetHours;
    private double _agGeminiWeeklyResetDays;

    public DevModeSettings(ISettingsStore settings)
    {
        _settings = settings;
        _isEnabled = _settings.GetBool(StorageKeys.DevMode.IsEnabled) ?? false;

        var storedSpend = _settings.GetDouble(StorageKeys.DevMode.Spend) ?? 0;
        _spend = storedSpend > 0 ? storedSpend : 45.50;

        _hasMaxBudget = _settings.GetBool(StorageKeys.DevMode.HasMaxBudget) ?? true;

        var storedMax = _settings.GetDouble(StorageKeys.DevMode.MaxBudget) ?? 0;
        _maxBudget = storedMax > 0 ? storedMax : 100.00;

        _hasReset = _settings.GetBool(StorageKeys.DevMode.HasReset) ?? true;

        var storedDaysRemaining = _settings.GetInt(StorageKeys.DevMode.DaysRemaining) ?? 0;
        _daysRemaining = storedDaysRemaining > 0 ? storedDaysRemaining : 12;

        var storedTotalDays = _settings.GetInt(StorageKeys.DevMode.TotalDays) ?? 0;
        _totalDays = storedTotalDays > 0 ? storedTotalDays : 30;

        _agGemini5hRemainingPct = Math.Clamp(_settings.GetDouble(StorageKeys.DevMode.AgGemini5hRemainingPct) ?? 72.0, 0.0, 100.0);
        _agGeminiWeeklyRemainingPct = Math.Clamp(_settings.GetDouble(StorageKeys.DevMode.AgGeminiWeeklyRemainingPct) ?? 84.0, 0.0, 100.0);
        _agThirdParty5hRemainingPct = Math.Clamp(_settings.GetDouble(StorageKeys.DevMode.AgThirdParty5hRemainingPct) ?? 100.0, 0.0, 100.0);
        _agThirdPartyWeeklyRemainingPct = Math.Clamp(_settings.GetDouble(StorageKeys.DevMode.AgThirdPartyWeeklyRemainingPct) ?? 100.0, 0.0, 100.0);
        _agGemini5hResetHours = Math.Clamp(_settings.GetDouble(StorageKeys.DevMode.AgGemini5hResetHours) ?? 3.2, 0.1, 5.0);
        _agGeminiWeeklyResetDays = Math.Clamp(_settings.GetDouble(StorageKeys.DevMode.AgGeminiWeeklyResetDays) ?? 5.5, 0.1, 7.0);
    }

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (SetProperty(ref _isEnabled, value))
            {
                _settings.SetBool(StorageKeys.DevMode.IsEnabled, value);
            }
        }
    }

    public double Spend
    {
        get => _spend;
        set
        {
            if (SetProperty(ref _spend, value))
            {
                _settings.SetDouble(StorageKeys.DevMode.Spend, value);
            }
        }
    }

    public bool HasMaxBudget
    {
        get => _hasMaxBudget;
        set
        {
            if (SetProperty(ref _hasMaxBudget, value))
            {
                _settings.SetBool(StorageKeys.DevMode.HasMaxBudget, value);
            }
        }
    }

    public double MaxBudget
    {
        get => _maxBudget;
        set
        {
            if (SetProperty(ref _maxBudget, value))
            {
                _settings.SetDouble(StorageKeys.DevMode.MaxBudget, value);
            }
        }
    }

    public bool HasReset
    {
        get => _hasReset;
        set
        {
            if (SetProperty(ref _hasReset, value))
            {
                _settings.SetBool(StorageKeys.DevMode.HasReset, value);
            }
        }
    }

    public int DaysRemaining
    {
        get => _daysRemaining;
        set
        {
            if (SetProperty(ref _daysRemaining, value))
            {
                _settings.SetInt(StorageKeys.DevMode.DaysRemaining, value);
            }
        }
    }

    public int TotalDays
    {
        get => _totalDays;
        set
        {
            if (SetProperty(ref _totalDays, value))
            {
                _settings.SetInt(StorageKeys.DevMode.TotalDays, value);
            }
        }
    }

    public double AgGemini5hRemainingPct
    {
        get => _agGemini5hRemainingPct;
        set
        {
            var clamped = Math.Clamp(value, 0.0, 100.0);
            if (SetProperty(ref _agGemini5hRemainingPct, clamped))
            {
                _settings.SetDouble(StorageKeys.DevMode.AgGemini5hRemainingPct, clamped);
            }
        }
    }

    public double AgGeminiWeeklyRemainingPct
    {
        get => _agGeminiWeeklyRemainingPct;
        set
        {
            var clamped = Math.Clamp(value, 0.0, 100.0);
            if (SetProperty(ref _agGeminiWeeklyRemainingPct, clamped))
            {
                _settings.SetDouble(StorageKeys.DevMode.AgGeminiWeeklyRemainingPct, clamped);
            }
        }
    }

    public double AgThirdParty5hRemainingPct
    {
        get => _agThirdParty5hRemainingPct;
        set
        {
            var clamped = Math.Clamp(value, 0.0, 100.0);
            if (SetProperty(ref _agThirdParty5hRemainingPct, clamped))
            {
                _settings.SetDouble(StorageKeys.DevMode.AgThirdParty5hRemainingPct, clamped);
            }
        }
    }

    public double AgThirdPartyWeeklyRemainingPct
    {
        get => _agThirdPartyWeeklyRemainingPct;
        set
        {
            var clamped = Math.Clamp(value, 0.0, 100.0);
            if (SetProperty(ref _agThirdPartyWeeklyRemainingPct, clamped))
            {
                _settings.SetDouble(StorageKeys.DevMode.AgThirdPartyWeeklyRemainingPct, clamped);
            }
        }
    }

    public double AgGemini5hResetHours
    {
        get => _agGemini5hResetHours;
        set
        {
            var clamped = Math.Clamp(value, 0.1, 5.0);
            if (SetProperty(ref _agGemini5hResetHours, clamped))
            {
                _settings.SetDouble(StorageKeys.DevMode.AgGemini5hResetHours, clamped);
            }
        }
    }

    public double AgGeminiWeeklyResetDays
    {
        get => _agGeminiWeeklyResetDays;
        set
        {
            var clamped = Math.Clamp(value, 0.1, 7.0);
            if (SetProperty(ref _agGeminiWeeklyResetDays, clamped))
            {
                _settings.SetDouble(StorageKeys.DevMode.AgGeminiWeeklyResetDays, clamped);
            }
        }
    }
}
