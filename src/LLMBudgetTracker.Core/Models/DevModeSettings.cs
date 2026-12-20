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
}
