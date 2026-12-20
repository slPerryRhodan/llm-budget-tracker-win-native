using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;
using LLMBudgetTracker.Core.ViewModels;
using MediaColor = System.Windows.Media.Color;

namespace LLMBudgetTracker.App.Views;

public partial class SettingsWindow : Window
{
    private static readonly int[] RefreshOptions = [5, 15, 30, 60, 120];

    private readonly BudgetViewModel _viewModel;
    private readonly UpdateViewModel _updateViewModel;
    private readonly ISettingsStore _settings;
    private readonly ISecretStore _secrets;
    private readonly IAutoStartService _autoStart;
    private readonly IClipboardService _clipboard;

    private readonly bool _diagnosticsEnabled;
    private bool _suppressEvents;
    private bool _apiKeyConfigured;
    private bool _isTesting;
    private bool _devModeUnlocked;
    private int _versionTapCount;

    public SettingsWindow(
        BudgetViewModel viewModel,
        UpdateViewModel updateViewModel,
        ISettingsStore settings,
        ISecretStore secrets,
        IAutoStartService autoStart,
        IClipboardService clipboard)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _updateViewModel = updateViewModel;
        _settings = settings;
        _secrets = secrets;
        _autoStart = autoStart;
        _clipboard = clipboard;

#if DEBUG
        _diagnosticsEnabled = true;
#else
        _diagnosticsEnabled = false;
#endif
        _devModeUnlocked = _settings.GetBool(StorageKeys.DevMode.Unlocked) ?? false;

        PopulateOptions();
        LoadCurrentState();
    }

    private void PopulateOptions()
    {
        _suppressEvents = true;

        RefreshIntervalCombo.ItemsSource = RefreshOptions
            .Select(m => new IntOption(m, $"{m} minutes"))
            .ToList();
        RefreshIntervalCombo.DisplayMemberPath = nameof(IntOption.Label);

        DisplayModeCombo.ItemsSource = Enum.GetValues<MenuBarDisplayMode>()
            .Select(m => new EnumOption<MenuBarDisplayMode>(m, m.Label()))
            .ToList();
        DisplayModeCombo.DisplayMemberPath = nameof(EnumOption<MenuBarDisplayMode>.Label);

        IndicatorStyleCombo.ItemsSource = Enum.GetValues<MenuBarIconStyle>()
            .Select(s => new EnumOption<MenuBarIconStyle>(s, s.Label()))
            .ToList();
        IndicatorStyleCombo.DisplayMemberPath = nameof(EnumOption<MenuBarIconStyle>.Label);

        LinePositionCombo.ItemsSource = Enum.GetValues<MenuBarLinePosition>()
            .Select(p => new EnumOption<MenuBarLinePosition>(p, p.Label()))
            .ToList();
        LinePositionCombo.DisplayMemberPath = nameof(EnumOption<MenuBarLinePosition>.Label);

        _suppressEvents = false;
    }

    private void LoadCurrentState()
    {
        _suppressEvents = true;

        ProxyUrlBox.Text = _viewModel.EndpointUrl;
        _apiKeyConfigured = !_viewModel.DevMode.IsEnabled && _secrets.IsConfigured;
        ConnectionExpander.IsExpanded = !ConnectionSettings.StartsCollapsed(_viewModel.EndpointUrl, _apiKeyConfigured);
        UpdateConnectionSummary();
        UpdateConnectionValidation();

        AutoStartCheckBox.IsChecked = _autoStart.IsEnabled;
        CheckUpdatesCheckBox.IsChecked = _updateViewModel.IsEnabled;
        DailyActivityCheckBox.IsChecked = _viewModel.DailyActivityEnabled;

        RefreshIntervalCombo.SelectedItem = ((IList<IntOption>)RefreshIntervalCombo.ItemsSource)
            .FirstOrDefault(o => o.Value == _viewModel.UpdateIntervalMinutes)
            ?? ((IList<IntOption>)RefreshIntervalCombo.ItemsSource)[3];

        DisplayModeCombo.SelectedItem = ((IList<EnumOption<MenuBarDisplayMode>>)DisplayModeCombo.ItemsSource)
            .FirstOrDefault(o => o.Value == _viewModel.DisplayMode);
        FloatingWidgetCheckBox.IsChecked = _viewModel.FloatingWidgetEnabled;
        IndicatorStyleCombo.SelectedItem = ((IList<EnumOption<MenuBarIconStyle>>)IndicatorStyleCombo.ItemsSource)
            .FirstOrDefault(o => o.Value == _viewModel.IconStyle);
        LinePositionCombo.SelectedItem = ((IList<EnumOption<MenuBarLinePosition>>)LinePositionCombo.ItemsSource)
            .FirstOrDefault(o => o.Value == _viewModel.LinePosition);
        ShowRemainingCheckBox.IsChecked = _viewModel.ShowRemaining;

        UpdateDisplayRowVisibility();
        UpdateDevModeVisibility();
        VersionFooterText.Text = $"LLM Budget Tracker v{UpdateChecker.AppVersion}";

        _suppressEvents = false;
    }

    private ConnectionSettings CurrentConnectionSettings =>
        new(ProxyUrlBox.Text.Trim(), ApiKeyBox.Password, _apiKeyConfigured);

    private void UpdateConnectionSummary()
    {
        if (string.IsNullOrEmpty(_viewModel.EndpointUrl))
        {
            ConnectionSummaryText.Text = "Not configured";
            return;
        }

        ConnectionSummaryText.Text = Uri.TryCreate(_viewModel.EndpointUrl, UriKind.Absolute, out var uri)
            ? uri.Host
            : _viewModel.EndpointUrl;
    }

    private void UpdateConnectionValidation()
    {
        var cs = CurrentConnectionSettings;
        SavedKeyHintText.Visibility = _apiKeyConfigured ? Visibility.Visible : Visibility.Collapsed;
        CredentialNoticeBorder.Visibility = cs.ShowsKeychainNotice ? Visibility.Visible : Visibility.Collapsed;

        if (string.IsNullOrWhiteSpace(cs.ProxyUrl))
        {
            UrlValidationText.Visibility = Visibility.Collapsed;
        }
        else
        {
            try
            {
                _ = EndpointSecurity.NormalizedBaseUrlString(cs.ProxyUrl);
                UrlValidationText.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                UrlValidationText.Text = ex.Message;
                UrlValidationText.Visibility = Visibility.Visible;
            }
        }

        TestConnectionButton.IsEnabled = !_isTesting && cs.IsFormFilled;
        SaveConnectionButton.IsEnabled = !_isTesting && cs.CanSave;
    }

    private void OnConnectionInputChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        ConnectionStatusText.Text = "";
        UpdateConnectionValidation();
    }

    private async void OnTestConnectionClick(object sender, RoutedEventArgs e)
    {
        var cs = CurrentConnectionSettings;
        string normalizedUrl;
        try
        {
            normalizedUrl = EndpointSecurity.NormalizedBaseUrlString(cs.ProxyUrl);
        }
        catch (Exception ex)
        {
            SetConnectionStatus(ex.Message, isSuccess: false);
            return;
        }

        _isTesting = true;
        UpdateConnectionValidation();
        SetConnectionStatus("Testing connection...", isSuccess: null);

        try
        {
            var apiKey = cs.ApiKeyForTesting(_secrets.Load);
            var result = await _viewModel.TestConnectionAsync(normalizedUrl, apiKey);
            SetConnectionStatus(result.Message(), result.IsSuccess());
        }
        catch (Exception ex)
        {
            SetConnectionStatus(ex.Message, isSuccess: false);
        }
        finally
        {
            _isTesting = false;
            UpdateConnectionValidation();
        }
    }

    private void OnSaveConnectionClick(object sender, RoutedEventArgs e)
    {
        var cs = CurrentConnectionSettings;
        if (!cs.CanSave) return;

        try
        {
            var normalizedUrl = EndpointSecurity.NormalizedBaseUrlString(cs.ProxyUrl);
            cs.SaveApiKeyIfNeeded(_secrets.Save);
            _viewModel.EndpointUrl = normalizedUrl;
            ProxyUrlBox.Text = normalizedUrl;
            _viewModel.ClearDailyActivityData();
            ApiKeyBox.Password = "";
            _apiKeyConfigured = true;
            ConnectionExpander.IsExpanded = false;
            UpdateConnectionSummary();
            UpdateConnectionValidation();
            SetConnectionStatus("Settings saved", isSuccess: true);
            _ = _viewModel.RefreshAsync();
        }
        catch (Exception ex)
        {
            SetConnectionStatus(ex.Message, isSuccess: false);
        }
    }

    private void SetConnectionStatus(string message, bool? isSuccess)
    {
        ConnectionStatusText.Text = message;
        ConnectionStatusText.Foreground = isSuccess switch
        {
            true => new SolidColorBrush(MediaColor.FromRgb(34, 197, 94)),
            false => new SolidColorBrush(MediaColor.FromRgb(239, 68, 68)),
            null => (System.Windows.Media.Brush)FindResource("TextFillColorSecondaryBrush")
        };
    }

    private void OnAutoStartClick(object sender, RoutedEventArgs e)
    {
        var enabled = AutoStartCheckBox.IsChecked == true;
        try
        {
            _autoStart.SetEnabled(enabled);
            AutoStartErrorText.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            AutoStartErrorText.Text = ex.Message;
            AutoStartErrorText.Visibility = Visibility.Visible;
            AutoStartCheckBox.IsChecked = !enabled;
        }
    }

    private void OnCheckUpdatesClick(object sender, RoutedEventArgs e) =>
        _updateViewModel.IsEnabled = CheckUpdatesCheckBox.IsChecked == true;

    private void OnDailyActivityClick(object sender, RoutedEventArgs e) =>
        _ = _viewModel.SetDailyActivityEnabledAsync(DailyActivityCheckBox.IsChecked == true);

    private void OnRefreshIntervalChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        if (RefreshIntervalCombo.SelectedItem is IntOption opt)
        {
            _viewModel.UpdateIntervalMinutes = opt.Value;
        }
    }

    private void OnFloatingWidgetClick(object sender, RoutedEventArgs e)
    {
        _viewModel.FloatingWidgetEnabled = FloatingWidgetCheckBox.IsChecked == true;
        UpdateDisplayRowVisibility();
    }

    private void OnShowRemainingClick(object sender, RoutedEventArgs e) =>
        _viewModel.ShowRemaining = ShowRemainingCheckBox.IsChecked == true;

    private void OnDisplayChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        if (DisplayModeCombo.SelectedItem is EnumOption<MenuBarDisplayMode> dm) _viewModel.DisplayMode = dm.Value;
        if (IndicatorStyleCombo.SelectedItem is EnumOption<MenuBarIconStyle> ws) _viewModel.IconStyle = ws.Value;
        if (LinePositionCombo.SelectedItem is EnumOption<MenuBarLinePosition> lp) _viewModel.LinePosition = lp.Value;
        UpdateDisplayRowVisibility();
    }

    private void UpdateDisplayRowVisibility()
    {
        LinePositionRow.Visibility = _viewModel.IconStyle == MenuBarIconStyle.Line
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void UpdateDevModeVisibility()
    {
        AdvancedSectionBorder.Visibility = _diagnosticsEnabled && _devModeUnlocked
            ? Visibility.Visible
            : Visibility.Collapsed;
        VersionFooterText.Foreground = _diagnosticsEnabled && _devModeUnlocked
            ? new SolidColorBrush(MediaColor.FromRgb(249, 115, 22))
            : (System.Windows.Media.Brush)FindResource("TextFillColorSecondaryBrush");
    }

    private void OnVersionFooterClick(object sender, MouseButtonEventArgs e)
    {
        if (!_diagnosticsEnabled) return;
        _versionTapCount++;
        if (_versionTapCount < 7) return;

        _versionTapCount = 0;
        _devModeUnlocked = !_devModeUnlocked;
        _settings.SetBool(StorageKeys.DevMode.Unlocked, _devModeUnlocked);
        if (!_devModeUnlocked && _viewModel.DevMode.IsEnabled)
        {
            _viewModel.DevMode.IsEnabled = false;
            _ = _viewModel.RefreshAsync();
        }

        UpdateDevModeVisibility();
    }

    private void OnOpenDevModeClick(object sender, RoutedEventArgs e)
    {
        var window = new DevModeWindow(_viewModel, _clipboard) { Owner = this };
        window.ShowDialog();
    }

    private void OnResetAppClick(object sender, RoutedEventArgs e)
    {
        var confirm = System.Windows.MessageBox.Show(
            this,
            "This will erase all settings, cached data, the stored API key, and request logs. The app will relaunch automatically.",
            "Reset to Initial State?",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning);

        if (confirm == MessageBoxResult.OK)
        {
            _viewModel.ResetToInitialState();
        }
    }

    private sealed record IntOption(int Value, string Label);
    private sealed record EnumOption<T>(T Value, string Label);
}
