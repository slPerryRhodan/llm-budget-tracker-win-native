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

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Closed += (_, _) => _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
    }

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
            nameof(BudgetViewModel.HideSystemTrayIcons))
        {
            Dispatcher.BeginInvoke(SyncFloatingWidgetControls);
        }
    }

    private void SyncFloatingWidgetControls()
    {
        _suppressEvents = true;
        FloatingWidgetCheckBox.IsChecked = _viewModel.FloatingWidgetEnabled;
        DockToTaskbarCheckBox.IsChecked = _viewModel.FloatingWidgetDockedToTaskbar;
        TaskbarLockedCheckBox.IsChecked = _viewModel.FloatingWidgetTaskbarLocked;
        DockedLayoutCombo.SelectedItem = ((IList<EnumOption<TaskbarWidgetLayoutMode>>)DockedLayoutCombo.ItemsSource)
            .FirstOrDefault(o => o.Value == _viewModel.TaskbarWidgetLayout);
        DockedStyleCombo.SelectedItem = ((IList<EnumOption<DockedWidgetVisualStyle>>)DockedStyleCombo.ItemsSource)
            .FirstOrDefault(o => o.Value == _viewModel.DockedWidgetStyle);
        FloatingWidgetTopmostCheckBox.IsChecked = _viewModel.FloatingWidgetTopmost;
        HideTrayIconsCheckBox.IsChecked = _viewModel.HideSystemTrayIcons;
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

        LiteLLMEnabledCheckBox.IsChecked = _viewModel.LiteLLMEnabled;
        ConnectionExpander.IsEnabled = _viewModel.LiteLLMEnabled;
        ProxyUrlBox.Text = _viewModel.EndpointUrl;
        _apiKeyConfigured = !_viewModel.DevMode.IsEnabled && _secrets.IsConfigured;
        ConnectionExpander.IsExpanded = _viewModel.LiteLLMEnabled && !ConnectionSettings.StartsCollapsed(_viewModel.EndpointUrl, _apiKeyConfigured);
        UpdateConnectionSummary();
        UpdateConnectionValidation();

        AntigravityEnabledCheckBox.IsChecked = _antigravityViewModel.IsEnabled;
        AntigravitySettingsPanel.Visibility = _antigravityViewModel.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        AntigravityCliPathBox.Text = _antigravityViewModel.CliPath;
        AntigravityDetectedBadge.Text = _antigravityViewModel.ResolvedCliPath is not null
            ? "CLI detected"
            : "CLI not found";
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
        UpdateAntigravityTrayRowVisibility();

        AutoStartCheckBox.IsChecked = _autoStart.IsEnabled;
        CheckUpdatesCheckBox.IsChecked = _updateViewModel.IsEnabled;
        DailyActivityCheckBox.IsChecked = _viewModel.DailyActivityEnabled;

        RefreshIntervalCombo.SelectedItem = ((IList<IntOption>)RefreshIntervalCombo.ItemsSource)
            .FirstOrDefault(o => o.Value == _viewModel.UpdateIntervalMinutes)
            ?? ((IList<IntOption>)RefreshIntervalCombo.ItemsSource)[3];

        var floatMetrics = _viewModel.FloatingWidgetMetrics;
        FloatMetricLiteLLM.IsChecked = floatMetrics.Contains(FloatingMetricKeys.LiteLLM);
        FloatMetricGemini5h.IsChecked = floatMetrics.Contains(FloatingMetricKeys.Gemini5h);
        FloatMetricGeminiWeekly.IsChecked = floatMetrics.Contains(FloatingMetricKeys.GeminiWeekly);
        FloatMetric3p5h.IsChecked = floatMetrics.Contains(FloatingMetricKeys.ThirdParty5h);
        FloatMetric3pWeekly.IsChecked = floatMetrics.Contains(FloatingMetricKeys.ThirdPartyWeekly);

        DisplayModeCombo.SelectedItem = ((IList<EnumOption<MenuBarDisplayMode>>)DisplayModeCombo.ItemsSource)
            .FirstOrDefault(o => o.Value == _viewModel.DisplayMode);
        FloatingWidgetCheckBox.IsChecked = _viewModel.FloatingWidgetEnabled;
        DockToTaskbarCheckBox.IsChecked = _viewModel.FloatingWidgetDockedToTaskbar;
        TaskbarLockedCheckBox.IsChecked = _viewModel.FloatingWidgetTaskbarLocked;
        DockedLayoutCombo.SelectedItem = ((IList<EnumOption<TaskbarWidgetLayoutMode>>)DockedLayoutCombo.ItemsSource)
            .FirstOrDefault(o => o.Value == _viewModel.TaskbarWidgetLayout);
        DockedStyleCombo.SelectedItem = ((IList<EnumOption<DockedWidgetVisualStyle>>)DockedStyleCombo.ItemsSource)
            .FirstOrDefault(o => o.Value == _viewModel.DockedWidgetStyle);
        FloatingWidgetTopmostCheckBox.IsChecked = _viewModel.FloatingWidgetTopmost;
        HideTrayIconsCheckBox.IsChecked = _viewModel.HideSystemTrayIcons;
        var opacityPct = Math.Round(_viewModel.FloatingWidgetOpacity * 100.0);
        FloatingWidgetOpacitySlider.Value = opacityPct;
        FloatingWidgetOpacityText.Text = $"{opacityPct.ToString("F0", CultureInfo.InvariantCulture)}%";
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

    private void OnDockToTaskbarClick(object sender, RoutedEventArgs e)
    {
        _viewModel.FloatingWidgetDockedToTaskbar = DockToTaskbarCheckBox.IsChecked == true;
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

    private void OnHideTrayIconsClick(object sender, RoutedEventArgs e)
    {
        _viewModel.HideSystemTrayIcons = HideTrayIconsCheckBox.IsChecked == true;
        UpdateDisplayRowVisibility();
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
        DockToTaskbarCheckBox.Visibility = widgetOn ? Visibility.Visible : Visibility.Collapsed;
        DockedLayoutRow.Visibility = docked ? Visibility.Visible : Visibility.Collapsed;
        DockedStyleRow.Visibility = docked ? Visibility.Visible : Visibility.Collapsed;
        DockedLockRow.Visibility = docked ? Visibility.Visible : Visibility.Collapsed;
        FloatingWidgetTopmostCheckBox.Visibility = widgetOn && !docked
            ? Visibility.Visible
            : Visibility.Collapsed;
        FloatingWidgetOpacityRow.Visibility = showOpacity
            ? Visibility.Visible
            : Visibility.Collapsed;
        FloatingWidgetMetricsPanel.Visibility = widgetOn
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnLiteLLMEnabledClick(object sender, RoutedEventArgs e)
    {
        var enabled = LiteLLMEnabledCheckBox.IsChecked == true;
        _viewModel.LiteLLMEnabled = enabled;
        ConnectionExpander.IsEnabled = enabled;
        if (enabled)
        {
            _ = _viewModel.RefreshAsync();
        }
    }

    private void OnAntigravityEnabledClick(object sender, RoutedEventArgs e)
    {
        var enabled = AntigravityEnabledCheckBox.IsChecked == true;
        _antigravityViewModel.IsEnabled = enabled;
        AntigravitySettingsPanel.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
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
            AntigravityDetectedBadge.Text = result.ResolvedCliPath is not null ? "CLI detected" : "CLI not found";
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
        AntigravityDetectedBadge.Text = _antigravityViewModel.ResolvedCliPath is not null
            ? "CLI detected"
            : "CLI not found";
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
