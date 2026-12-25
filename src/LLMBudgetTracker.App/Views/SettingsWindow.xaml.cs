using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LLMBudgetTracker.App.Services;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;
using LLMBudgetTracker.Core.ViewModels;
using MediaColor = System.Windows.Media.Color;

namespace LLMBudgetTracker.App.Views;

public partial class SettingsWindow : Window
{
    private static readonly int[] RefreshOptions = [1, 5, 10, 15, 30, 60];
    private static int _lastSelectedPageIndex = -1;

    private readonly BudgetViewModel _viewModel;
    private readonly AntigravityViewModel _antigravityViewModel;
    private readonly UpdateViewModel _updateViewModel;
    private readonly ISettingsStore _settings;
    private readonly ISecretStore _secrets;
    private readonly IAutoStartService _autoStart;
    private readonly IClipboardService _clipboard;

    private readonly bool _diagnosticsEnabled;
    private bool _suppressEvents;
    private bool _apiKeyConfigured;
    private bool _isTesting;
    private bool _isTestingAntigravity;
    private bool _devModeUnlocked;
    private int _versionTapCount;

    public SettingsWindow(
        BudgetViewModel viewModel,
        AntigravityViewModel antigravityViewModel,
        UpdateViewModel updateViewModel,
        ISettingsStore settings,
        ISecretStore secrets,
        IAutoStartService autoStart,
        IClipboardService clipboard)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _antigravityViewModel = antigravityViewModel;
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
        SelectInitialPage();

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _antigravityViewModel.PropertyChanged += OnAntigravityPropertyChanged;
        _viewModel.DevMode.PropertyChanged += OnDevModePropertyChanged;
        _updateViewModel.PropertyChanged += OnUpdateViewModelPropertyChanged;
        Closed += (_, _) =>
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _antigravityViewModel.PropertyChanged -= OnAntigravityPropertyChanged;
            _viewModel.DevMode.PropertyChanged -= OnDevModePropertyChanged;
            _updateViewModel.PropertyChanged -= OnUpdateViewModelPropertyChanged;
        };
    }

    private void SelectInitialPage()
    {
        var hasActiveProvider = _viewModel.IsLiteLLMActive || _antigravityViewModel.IsActive;
        var targetIndex = !hasActiveProvider
            ? 0
            : (_lastSelectedPageIndex is >= 0 and <= 3 ? _lastSelectedPageIndex : 0);

        SelectPage(targetIndex);
    }

    private void SelectPage(int index)
    {
        _suppressEvents = true;
        NavProviders.IsChecked = index == 0;
        NavAppearanceTray.IsChecked = index == 1;
        NavWidget.IsChecked = index == 2;
        NavGeneral.IsChecked = index == 3;
        _suppressEvents = false;

        PageProviders.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        PageAppearanceTray.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        PageWidget.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        PageGeneral.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;
        _lastSelectedPageIndex = index;
    }

    private void OnNavSelectionChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        if (NavProviders.IsChecked == true) SelectPage(0);
        else if (NavAppearanceTray.IsChecked == true) SelectPage(1);
        else if (NavWidget.IsChecked == true) SelectPage(2);
        else if (NavGeneral.IsChecked == true) SelectPage(3);
    }

    private void OnGoToProvidersClick(object sender, RoutedEventArgs e) => SelectPage(0);

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is
            nameof(BudgetViewModel.FloatingWidgetOpacity) or
            nameof(BudgetViewModel.FloatingWidgetTopmost) or
            nameof(BudgetViewModel.FloatingWidgetEnabled) or
            nameof(BudgetViewModel.FloatingWidgetDockedToTaskbar) or
            nameof(BudgetViewModel.FloatingWidgetTaskbarLocked) or
            nameof(BudgetViewModel.TaskbarWidgetLayout) or
            nameof(BudgetViewModel.DockedWidgetStyle) or
            nameof(BudgetViewModel.HideSystemTrayIcons) or
            nameof(BudgetViewModel.ShowProviderTrayIcons) or
            nameof(BudgetViewModel.IconStyle) or
            nameof(BudgetViewModel.LinePosition) or
            nameof(BudgetViewModel.DisplayMode) or
            nameof(BudgetViewModel.ShowRemaining) or
            nameof(BudgetViewModel.LiteLLMEnabled) or
            nameof(BudgetViewModel.IsLiteLLMConfigured) or
            nameof(BudgetViewModel.IsLiteLLMActive) or
            nameof(BudgetViewModel.EndpointUrl))
        {
            Dispatcher.BeginInvoke(() =>
            {
                SyncDisplayControls();
                RefreshProviderDependentUI();
            });
        }
    }

    private void OnAntigravityPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is
            nameof(AntigravityViewModel.IsEnabled) or
            nameof(AntigravityViewModel.IsConfigured) or
            nameof(AntigravityViewModel.IsActive) or
            nameof(AntigravityViewModel.ResolvedCliPath) or
            nameof(AntigravityViewModel.TrayMode) or
            nameof(AntigravityViewModel.PinnedBucketId) or
            nameof(AntigravityViewModel.ExtraTrayBuckets))
        {
            Dispatcher.BeginInvoke(RefreshProviderDependentUI);
        }
    }

    private void OnDevModePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DevModeSettings.IsEnabled))
        {
            Dispatcher.BeginInvoke(() =>
            {
                _apiKeyConfigured = !_viewModel.DevMode.IsEnabled && _secrets.IsConfigured;
                UpdateConnectionValidation();
                RefreshProviderDependentUI();
            });
        }
    }

    private void OnUpdateViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        Dispatcher.BeginInvoke(SyncUpdateControls);

    private void SyncUpdateControls()
    {
        var update = _updateViewModel.AvailableUpdate;
        var checking = _updateViewModel.IsChecking;
        var installing = _updateViewModel.IsInstalling;

        CheckUpdatesNowButton.IsEnabled = !checking && !installing;
        CheckUpdatesNowButton.Content = checking ? "Checking…" : "Check Now";

        InstallUpdateButton.Visibility = update is not null ? Visibility.Visible : Visibility.Collapsed;
        InstallUpdateButton.IsEnabled = !installing;
        if (update is not null)
        {
            InstallUpdateButton.Content = installing
                ? "Installing…"
                : (update.CanAutoInstall ? $"Install v{update.Version}" : $"Open v{update.Version}");
        }

        if (installing)
        {
            SettingsUpdateProgressBar.Visibility = Visibility.Visible;
            if (_updateViewModel.InstallProgress is double progress)
            {
                SettingsUpdateProgressBar.IsIndeterminate = false;
                SettingsUpdateProgressBar.Value = progress;
            }
            else
            {
                SettingsUpdateProgressBar.IsIndeterminate = true;
            }
        }
        else
        {
            SettingsUpdateProgressBar.Visibility = Visibility.Collapsed;
        }

        if (!string.IsNullOrWhiteSpace(_updateViewModel.StatusMessage))
        {
            UpdateStatusText.Text = _updateViewModel.StatusMessage;
            UpdateStatusText.Foreground = _updateViewModel.IsStatusError
                ? new SolidColorBrush(MediaColor.FromRgb(239, 68, 68))
                : (update is not null
                    ? new SolidColorBrush(MediaColor.FromRgb(34, 197, 94))
                    : (System.Windows.Media.Brush)FindResource("TextFillColorSecondaryBrush"));
        }
        else if (update is not null)
        {
            UpdateStatusText.Text = $"Version {update.Version} is available (current: v{_updateViewModel.CurrentVersion}).";
            UpdateStatusText.Foreground = new SolidColorBrush(MediaColor.FromRgb(34, 197, 94));
        }
        else
        {
            UpdateStatusText.Text = $"Installed version: v{_updateViewModel.CurrentVersion}";
            UpdateStatusText.Foreground = (System.Windows.Media.Brush)FindResource("TextFillColorSecondaryBrush");
        }
    }

    private void SyncDisplayControls()
    {
        _suppressEvents = true;

        ShowProviderTrayIconsCheckBox.IsChecked = _viewModel.ShowProviderTrayIcons;
        FloatingWidgetCheckBox.IsChecked = _viewModel.FloatingWidgetEnabled;
        PlacementDockedRadio.IsChecked = _viewModel.FloatingWidgetDockedToTaskbar;
        PlacementFloatingRadio.IsChecked = !_viewModel.FloatingWidgetDockedToTaskbar;
        TaskbarLockedCheckBox.IsChecked = _viewModel.FloatingWidgetTaskbarLocked;
        DockedLayoutCombo.SelectedItem = ((IList<EnumOption<TaskbarWidgetLayoutMode>>)DockedLayoutCombo.ItemsSource)
            .FirstOrDefault(o => o.Value == _viewModel.TaskbarWidgetLayout);
        DockedStyleCombo.SelectedItem = ((IList<EnumOption<DockedWidgetVisualStyle>>)DockedStyleCombo.ItemsSource)
            .FirstOrDefault(o => o.Value == _viewModel.DockedWidgetStyle);
        FloatingWidgetTopmostCheckBox.IsChecked = _viewModel.FloatingWidgetTopmost;
        DisplayModeCombo.SelectedItem = ((IList<EnumOption<MenuBarDisplayMode>>)DisplayModeCombo.ItemsSource)
            .FirstOrDefault(o => o.Value == _viewModel.DisplayMode);
        IndicatorStyleCombo.SelectedItem = ((IList<EnumOption<MenuBarIconStyle>>)IndicatorStyleCombo.ItemsSource)
            .FirstOrDefault(o => o.Value == _viewModel.IconStyle);
        LinePositionCombo.SelectedItem = ((IList<EnumOption<MenuBarLinePosition>>)LinePositionCombo.ItemsSource)
            .FirstOrDefault(o => o.Value == _viewModel.LinePosition);
        ShowRemainingCheckBox.IsChecked = _viewModel.ShowRemaining;

        var pct = Math.Round(_viewModel.FloatingWidgetOpacity * 100.0);
        FloatingWidgetOpacitySlider.Value = pct;
        FloatingWidgetOpacityText.Text = $"{pct.ToString("F0", CultureInfo.InvariantCulture)}%";

        UpdateDisplayRowVisibility();
        _suppressEvents = false;
    }

    private void PopulateOptions()
    {
        _suppressEvents = true;

        RefreshIntervalCombo.ItemsSource = RefreshOptions
            .Select(m => new IntOption(m, m == 1 ? "1 minute" : $"{m} minutes"))
            .ToList();
        RefreshIntervalCombo.DisplayMemberPath = nameof(IntOption.Label);

        AntigravityTrayModeCombo.ItemsSource = Enum.GetValues<AntigravityTrayMode>()
            .Select(m => new EnumOption<AntigravityTrayMode>(m, m.Label()))
            .ToList();
        AntigravityTrayModeCombo.DisplayMemberPath = nameof(EnumOption<AntigravityTrayMode>.Label);

        AntigravityPinnedBucketCombo.ItemsSource = new[]
        {
            new StringOption(FloatingMetricKeys.Gemini5h, FloatingMetricKeys.DisplayName(FloatingMetricKeys.Gemini5h)),
            new StringOption(FloatingMetricKeys.GeminiWeekly, FloatingMetricKeys.DisplayName(FloatingMetricKeys.GeminiWeekly)),
            new StringOption(FloatingMetricKeys.ThirdParty5h, FloatingMetricKeys.DisplayName(FloatingMetricKeys.ThirdParty5h)),
            new StringOption(FloatingMetricKeys.ThirdPartyWeekly, FloatingMetricKeys.DisplayName(FloatingMetricKeys.ThirdPartyWeekly))
        };
        AntigravityPinnedBucketCombo.DisplayMemberPath = nameof(StringOption.Label);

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

        DockedLayoutCombo.ItemsSource = Enum.GetValues<TaskbarWidgetLayoutMode>()
            .Select(m => new EnumOption<TaskbarWidgetLayoutMode>(m, m.Label()))
            .ToList();
        DockedLayoutCombo.DisplayMemberPath = nameof(EnumOption<TaskbarWidgetLayoutMode>.Label);

        DockedStyleCombo.ItemsSource = Enum.GetValues<DockedWidgetVisualStyle>()
            .Select(s => new EnumOption<DockedWidgetVisualStyle>(s, s.Label()))
            .ToList();
        DockedStyleCombo.DisplayMemberPath = nameof(EnumOption<DockedWidgetVisualStyle>.Label);

        _suppressEvents = false;
    }

    private void LoadCurrentState()
    {
        _suppressEvents = true;

        // Providers — LiteLLM
        LiteLLMEnabledCheckBox.IsChecked = _viewModel.LiteLLMEnabled;
        ProxyUrlBox.Text = _viewModel.EndpointUrl;
        _apiKeyConfigured = !_viewModel.DevMode.IsEnabled && _secrets.IsConfigured;
        ConnectionExpander.IsExpanded = !ConnectionSettings.StartsCollapsed(_viewModel.EndpointUrl, _apiKeyConfigured);
        UpdateConnectionSummary();
        UpdateConnectionValidation();

        // Providers — Antigravity
        AntigravityEnabledCheckBox.IsChecked = _antigravityViewModel.IsEnabled;
        AntigravityCliPathBox.Text = _antigravityViewModel.CliPath;
        AntigravityCliExpander.IsExpanded = string.IsNullOrWhiteSpace(_antigravityViewModel.ResolvedCliPath);
        AntigravityTrayModeCombo.SelectedItem = ((IList<EnumOption<AntigravityTrayMode>>)AntigravityTrayModeCombo.ItemsSource)
            .FirstOrDefault(o => o.Value == _antigravityViewModel.TrayMode);
        AntigravityPinnedBucketCombo.SelectedItem = ((IList<StringOption>)AntigravityPinnedBucketCombo.ItemsSource)
            .FirstOrDefault(o => string.Equals(o.Value, _antigravityViewModel.PinnedBucketId, StringComparison.OrdinalIgnoreCase))
            ?? ((IList<StringOption>)AntigravityPinnedBucketCombo.ItemsSource)[0];
        var extras = new HashSet<string>(_antigravityViewModel.ExtraTrayBuckets, StringComparer.OrdinalIgnoreCase);
        ExtraIconGemini5h.IsChecked = extras.Contains(FloatingMetricKeys.Gemini5h);
        ExtraIconGeminiWeekly.IsChecked = extras.Contains(FloatingMetricKeys.GeminiWeekly);
        ExtraIcon3p5h.IsChecked = extras.Contains(FloatingMetricKeys.ThirdParty5h);
        ExtraIcon3pWeekly.IsChecked = extras.Contains(FloatingMetricKeys.ThirdPartyWeekly);
        AntigravityNotificationsCheckBox.IsChecked = _antigravityViewModel.NotificationsEnabled;

        // General
        AutoStartCheckBox.IsChecked = _autoStart.IsEnabled;
        CheckUpdatesCheckBox.IsChecked = _updateViewModel.IsEnabled;
        DailyActivityCheckBox.IsChecked = _viewModel.DailyActivityEnabled;
        RefreshIntervalCombo.SelectedItem = ((IList<IntOption>)RefreshIntervalCombo.ItemsSource)
            .FirstOrDefault(o => o.Value == _viewModel.UpdateIntervalMinutes)
            ?? ((IList<IntOption>)RefreshIntervalCombo.ItemsSource)[3];

        // Floating Widget Metrics
        var floatMetrics = _viewModel.FloatingWidgetMetrics;
        FloatMetricLiteLLM.IsChecked = floatMetrics.Contains(FloatingMetricKeys.LiteLLM);
        FloatMetricGemini5h.IsChecked = floatMetrics.Contains(FloatingMetricKeys.Gemini5h);
        FloatMetricGeminiWeekly.IsChecked = floatMetrics.Contains(FloatingMetricKeys.GeminiWeekly);
        FloatMetric3p5h.IsChecked = floatMetrics.Contains(FloatingMetricKeys.ThirdParty5h);
        FloatMetric3pWeekly.IsChecked = floatMetrics.Contains(FloatingMetricKeys.ThirdPartyWeekly);

        _suppressEvents = false;

        SyncDisplayControls();
        SyncUpdateControls();
        RefreshProviderDependentUI();
        UpdateDevModeVisibility();
        VersionFooterText.Text = $"LLM Budget Tracker v{UpdateChecker.AppVersion}";
    }

    private void RefreshProviderDependentUI()
    {
        var liteEnabled = _viewModel.LiteLLMEnabled;
        var liteActive = _viewModel.IsLiteLLMActive;
        var agEnabled = _antigravityViewModel.IsEnabled;
        var agActive = _antigravityViewModel.IsActive;
        var anyActive = liteActive || agActive;

        // LiteLLM card & status pill
        LiteLLMBodyPanel.Visibility = liteEnabled ? Visibility.Visible : Visibility.Collapsed;
        if (!liteEnabled)
        {
            SetStatusPill(LiteLLMStatusPill, LiteLLMStatusBadge, "Disabled", StatusTone.Muted);
        }
        else if (_viewModel.DevMode.IsEnabled)
        {
            SetStatusPill(LiteLLMStatusPill, LiteLLMStatusBadge, "Dev Mode", StatusTone.Accent);
        }
        else if (liteActive)
        {
            var host = Uri.TryCreate(_viewModel.EndpointUrl, UriKind.Absolute, out var uri)
                ? uri.Host
                : "configured";
            SetStatusPill(LiteLLMStatusPill, LiteLLMStatusBadge, $"Connected · {host}", StatusTone.Success);
        }
        else
        {
            SetStatusPill(LiteLLMStatusPill, LiteLLMStatusBadge, "Not configured", StatusTone.Warning);
        }
        UpdateConnectionSummary();

        // Antigravity card & status pill
        AntigravitySettingsPanel.Visibility = agEnabled ? Visibility.Visible : Visibility.Collapsed;
        AntigravityCliSummaryText.Text = _antigravityViewModel.ResolvedCliPath is not null
            ? (string.IsNullOrWhiteSpace(_antigravityViewModel.CliPath) ? "Auto-detected on PATH" : "Custom path")
            : "Not found";
        if (!agEnabled)
        {
            SetStatusPill(AntigravityStatusPill, AntigravityStatusBadge, "Disabled", StatusTone.Muted);
        }
        else if (_viewModel.DevMode.IsEnabled)
        {
            SetStatusPill(AntigravityStatusPill, AntigravityStatusBadge, "Dev Mode", StatusTone.Accent);
        }
        else if (agActive)
        {
            SetStatusPill(AntigravityStatusPill, AntigravityStatusBadge, "CLI detected", StatusTone.Success);
        }
        else
        {
            SetStatusPill(AntigravityStatusPill, AntigravityStatusBadge, "CLI not found", StatusTone.Warning);
        }

        // Banners on Display pages
        var bannerVisibility = anyActive ? Visibility.Collapsed : Visibility.Visible;
        TrayNoProviderBanner.Visibility = bannerVisibility;
        WidgetNoProviderBanner.Visibility = bannerVisibility;

        // Appearance & Tray conditional sections
        LiteLLMDisplayModeRow.Visibility = liteActive ? Visibility.Visible : Visibility.Collapsed;
        AntigravityTraySection.Visibility = _viewModel.ShowProviderTrayIcons && agActive
            ? Visibility.Visible
            : Visibility.Collapsed;
        UpdateAntigravityTrayRowVisibility();

        // Widget Metrics card (visible only when widget enabled AND 2+ active metrics exist)
        var availableMetricCount = (liteActive ? 1 : 0) + (agActive ? 4 : 0);
        WidgetMetricsCard.Visibility = _viewModel.FloatingWidgetEnabled && availableMetricCount >= 2
            ? Visibility.Visible
            : Visibility.Collapsed;

        FloatMetricLiteLLM.Visibility = liteActive ? Visibility.Visible : Visibility.Collapsed;
        var agMetricVis = agActive ? Visibility.Visible : Visibility.Collapsed;
        FloatMetricGemini5h.Visibility = agMetricVis;
        FloatMetricGeminiWeekly.Visibility = agMetricVis;
        FloatMetric3p5h.Visibility = agMetricVis;
        FloatMetric3pWeekly.Visibility = agMetricVis;

        UpdateDisplayRowVisibility();
    }

    private enum StatusTone { Muted, Success, Warning, Accent }

    private void SetStatusPill(Border pill, TextBlock badge, string text, StatusTone tone)
    {
        badge.Text = text;
        switch (tone)
        {
            case StatusTone.Success:
                pill.Background = new SolidColorBrush(MediaColor.FromArgb(36, 34, 197, 94));
                badge.Foreground = new SolidColorBrush(MediaColor.FromRgb(34, 197, 94));
                break;
            case StatusTone.Warning:
                pill.Background = new SolidColorBrush(MediaColor.FromArgb(36, 245, 158, 11));
                badge.Foreground = new SolidColorBrush(MediaColor.FromRgb(245, 158, 11));
                break;
            case StatusTone.Accent:
                pill.Background = new SolidColorBrush(MediaColor.FromArgb(36, 249, 115, 22));
                badge.Foreground = new SolidColorBrush(MediaColor.FromRgb(249, 115, 22));
                break;
            default:
                pill.Background = new SolidColorBrush(MediaColor.FromArgb(28, 136, 136, 136));
                badge.Foreground = (System.Windows.Media.Brush)FindResource("TextFillColorSecondaryBrush");
                break;
        }
    }

    private ConnectionSettings GetCurrentConnectionSettings() =>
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
        var cs = GetCurrentConnectionSettings();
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
        var cs = GetCurrentConnectionSettings();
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
        var cs = GetCurrentConnectionSettings();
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
            _viewModel.NotifyCredentialsChanged();
            ConnectionExpander.IsExpanded = false;
            UpdateConnectionSummary();
            UpdateConnectionValidation();
            RefreshProviderDependentUI();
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

    private async void OnCheckUpdatesNowClick(object sender, RoutedEventArgs e) =>
        await _updateViewModel.CheckNowAsync();

    private async void OnInstallUpdateClick(object sender, RoutedEventArgs e) =>
        await _updateViewModel.InstallUpdateAsync();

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

    private void OnShowProviderTrayIconsClick(object sender, RoutedEventArgs e)
    {
        _viewModel.ShowProviderTrayIcons = ShowProviderTrayIconsCheckBox.IsChecked == true;
        RefreshProviderDependentUI();
    }

    private void OnFloatingWidgetClick(object sender, RoutedEventArgs e)
    {
        _viewModel.FloatingWidgetEnabled = FloatingWidgetCheckBox.IsChecked == true;
        RefreshProviderDependentUI();
    }

    private void OnPlacementChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        _viewModel.FloatingWidgetDockedToTaskbar = PlacementDockedRadio.IsChecked == true;
        UpdateDisplayRowVisibility();
    }

    private void OnDockedOptionsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        if (DockedLayoutCombo.SelectedItem is EnumOption<TaskbarWidgetLayoutMode> layout)
        {
            WindowBoundsPersistence.SaveDockedWidgetWidth(null, _settings);
            _viewModel.TaskbarWidgetLayout = layout.Value;
        }

        if (DockedStyleCombo.SelectedItem is EnumOption<DockedWidgetVisualStyle> style)
        {
            _viewModel.DockedWidgetStyle = style.Value;
        }

        UpdateDisplayRowVisibility();
    }

    private void OnTaskbarLockedClick(object sender, RoutedEventArgs e) =>
        _viewModel.FloatingWidgetTaskbarLocked = TaskbarLockedCheckBox.IsChecked == true;

    private void OnResetTaskbarPositionClick(object sender, RoutedEventArgs e)
    {
        WindowBoundsPersistence.SaveTaskbarOffsetX(null, _settings);
        WindowBoundsPersistence.SaveDockedWidgetWidth(null, _settings);
        _viewModel.RequestTaskbarAutoPosition();
    }

    private void OnFloatingWidgetTopmostClick(object sender, RoutedEventArgs e) =>
        _viewModel.FloatingWidgetTopmost = FloatingWidgetTopmostCheckBox.IsChecked == true;

    private void OnFloatingWidgetOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressEvents) return;
        var pct = Math.Round(e.NewValue);
        FloatingWidgetOpacityText.Text = $"{pct.ToString("F0", CultureInfo.InvariantCulture)}%";
        _viewModel.FloatingWidgetOpacity = pct / 100.0;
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
        var widgetOn = _viewModel.FloatingWidgetEnabled;
        var docked = widgetOn && _viewModel.FloatingWidgetDockedToTaskbar;
        var showOpacity = widgetOn && (!docked || _viewModel.DockedWidgetStyle == DockedWidgetVisualStyle.SmokedGlassPill);

        LinePositionRow.Visibility = _viewModel.IconStyle == MenuBarIconStyle.Line
            ? Visibility.Visible
            : Visibility.Collapsed;

        WidgetOptionsPanel.Visibility = widgetOn ? Visibility.Visible : Visibility.Collapsed;
        DockedOptionsPanel.Visibility = docked ? Visibility.Visible : Visibility.Collapsed;
        FloatingOnlyOptionsPanel.Visibility = widgetOn && !docked ? Visibility.Visible : Visibility.Collapsed;
        FloatingWidgetOpacityRow.Visibility = showOpacity ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnLiteLLMEnabledClick(object sender, RoutedEventArgs e)
    {
        var enabled = LiteLLMEnabledCheckBox.IsChecked == true;
        _viewModel.LiteLLMEnabled = enabled;
        RefreshProviderDependentUI();
        if (enabled)
        {
            _ = _viewModel.RefreshAsync();
        }
    }

    private void OnAntigravityEnabledClick(object sender, RoutedEventArgs e)
    {
        var enabled = AntigravityEnabledCheckBox.IsChecked == true;
        _antigravityViewModel.IsEnabled = enabled;
        RefreshProviderDependentUI();
        if (enabled)
        {
            _ = _antigravityViewModel.RefreshAsync();
        }
    }

    private void OnAntigravityPathChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressEvents) return;
        AntigravityStatusText.Text = "";
    }

    private async void OnTestAntigravityClick(object sender, RoutedEventArgs e)
    {
        if (_isTestingAntigravity) return;
        _isTestingAntigravity = true;
        TestAntigravityButton.IsEnabled = false;
        SetAntigravityStatus("Running `agy usage --json`...", isSuccess: null);

        try
        {
            var result = await _antigravityViewModel.TestConnectionAsync(AntigravityCliPathBox.Text);
            _antigravityViewModel.RefreshCliDetection();
            RefreshProviderDependentUI();
            SetAntigravityStatus(result.Message, result.Success);
        }
        finally
        {
            _isTestingAntigravity = false;
            TestAntigravityButton.IsEnabled = true;
        }
    }

    private void OnSaveAntigravityPathClick(object sender, RoutedEventArgs e)
    {
        _antigravityViewModel.CliPath = AntigravityCliPathBox.Text;
        _antigravityViewModel.RefreshCliDetection();
        if (_antigravityViewModel.ResolvedCliPath is not null)
        {
            AntigravityCliExpander.IsExpanded = false;
        }

        RefreshProviderDependentUI();
        SetAntigravityStatus("CLI path saved", isSuccess: true);
        if (_antigravityViewModel.IsEnabled)
        {
            _ = _antigravityViewModel.RefreshAsync();
        }
    }

    private void SetAntigravityStatus(string message, bool? isSuccess)
    {
        AntigravityStatusText.Text = message;
        AntigravityStatusText.Foreground = isSuccess switch
        {
            true => new SolidColorBrush(MediaColor.FromRgb(34, 197, 94)),
            false => new SolidColorBrush(MediaColor.FromRgb(239, 68, 68)),
            null => (System.Windows.Media.Brush)FindResource("TextFillColorSecondaryBrush")
        };
    }

    private void OnAntigravityTrayOptionsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        if (AntigravityTrayModeCombo.SelectedItem is EnumOption<AntigravityTrayMode> mode)
        {
            _antigravityViewModel.TrayMode = mode.Value;
        }

        if (AntigravityPinnedBucketCombo.SelectedItem is StringOption bucket)
        {
            _antigravityViewModel.PinnedBucketId = bucket.Value;
        }

        UpdateAntigravityTrayRowVisibility();
    }

    private void UpdateAntigravityTrayRowVisibility()
    {
        AntigravityPinnedBucketRow.Visibility = _antigravityViewModel.TrayMode == AntigravityTrayMode.SinglePinnedBucket
            ? Visibility.Visible
            : Visibility.Collapsed;
        AntigravityExtraIconsPanel.Visibility = _antigravityViewModel.TrayMode == AntigravityTrayMode.SeparateIconPerMetric
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnExtraTrayBucketsChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        var selected = new List<string>();
        if (ExtraIconGemini5h.IsChecked == true) selected.Add(FloatingMetricKeys.Gemini5h);
        if (ExtraIconGeminiWeekly.IsChecked == true) selected.Add(FloatingMetricKeys.GeminiWeekly);
        if (ExtraIcon3p5h.IsChecked == true) selected.Add(FloatingMetricKeys.ThirdParty5h);
        if (ExtraIcon3pWeekly.IsChecked == true) selected.Add(FloatingMetricKeys.ThirdPartyWeekly);
        if (selected.Count == 0)
        {
            ExtraIconGemini5h.IsChecked = true;
            selected.Add(FloatingMetricKeys.Gemini5h);
        }

        _antigravityViewModel.ExtraTrayBuckets = selected;
    }

    private void OnAntigravityNotificationsClick(object sender, RoutedEventArgs e) =>
        _antigravityViewModel.NotificationsEnabled = AntigravityNotificationsCheckBox.IsChecked == true;

    private void OnFloatingMetricsChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        _viewModel.SetFloatingWidgetMetricEnabled(FloatingMetricKeys.LiteLLM, FloatMetricLiteLLM.IsChecked == true);
        _viewModel.SetFloatingWidgetMetricEnabled(FloatingMetricKeys.Gemini5h, FloatMetricGemini5h.IsChecked == true);
        _viewModel.SetFloatingWidgetMetricEnabled(FloatingMetricKeys.GeminiWeekly, FloatMetricGeminiWeekly.IsChecked == true);
        _viewModel.SetFloatingWidgetMetricEnabled(FloatingMetricKeys.ThirdParty5h, FloatMetric3p5h.IsChecked == true);
        _viewModel.SetFloatingWidgetMetricEnabled(FloatingMetricKeys.ThirdPartyWeekly, FloatMetric3pWeekly.IsChecked == true);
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
        var window = new DevModeWindow(_viewModel, _antigravityViewModel, _clipboard) { Owner = this };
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
    private sealed record StringOption(string Value, string Label);
    private sealed record EnumOption<T>(T Value, string Label);
}
