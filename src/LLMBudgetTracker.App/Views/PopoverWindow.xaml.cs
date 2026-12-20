using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LLMBudgetTracker.App.Services;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;
using LLMBudgetTracker.Core.ViewModels;
using SkiaSharp;
using MediaColor = System.Windows.Media.Color;
using MediaColorConverter = System.Windows.Media.ColorConverter;

namespace LLMBudgetTracker.App.Views;

public partial class PopoverWindow : Window
{
    private const string AllModelsSentinel = "All Models";

    private readonly BudgetViewModel _viewModel;
    private readonly UpdateViewModel _updateViewModel;
    private readonly ISettingsStore _settings;
    private readonly IAutoStartService _autoStart;
    private readonly Action _openSettings;
    private readonly Action _openDashboard;
    private readonly Action _quitApp;

    private bool _suppressSelectionEvents = true;
    private MetricKind _selectedMetric;
    private string? _selectedModel;
    private ModelRange _selectedRange;

    public PopoverWindow(
        BudgetViewModel viewModel,
        UpdateViewModel updateViewModel,
        ISettingsStore settings,
        IAutoStartService autoStart,
        Action openSettings,
        Action openDashboard,
        Action quitApp)
    {
        _viewModel = viewModel;
        _updateViewModel = updateViewModel;
        _settings = settings;
        _autoStart = autoStart;
        _openSettings = openSettings;
        _openDashboard = openDashboard;
        _quitApp = quitApp;

        InitializeComponent();
        WindowBoundsPersistence.ApplyWindows11RoundedCorners(this);

        _selectedMetric = ChartSelectionExtensions.ParseMetricKind(_settings.GetString(StorageKeys.ChartUi.UnifiedChartMetric));
        var storedModel = _settings.GetString(StorageKeys.ChartUi.UnifiedChartModel);
        _selectedModel = string.IsNullOrEmpty(storedModel) ? null : storedModel;
        _selectedRange = ChartSelectionExtensions.ParseModelRange(_settings.GetString(StorageKeys.ChartUi.ModelSpendRange));

        InitializeControls();

        _viewModel.PropertyChanged += OnAnyViewModelPropertyChanged;
        _updateViewModel.PropertyChanged += OnAnyViewModelPropertyChanged;
        Deactivated += (_, _) => Hide();
        SizeChanged += (_, _) => UpdateBudgetBarWidth();
        Closed += (_, _) =>
        {
            _viewModel.PropertyChanged -= OnAnyViewModelPropertyChanged;
            _updateViewModel.PropertyChanged -= OnAnyViewModelPropertyChanged;
        };

        RefreshDisplay();
    }

    private void InitializeControls()
    {
        _suppressSelectionEvents = true;
        MetricSpendRadio.IsChecked = _selectedMetric == MetricKind.Spend;
        MetricTokensRadio.IsChecked = _selectedMetric == MetricKind.Tokens;
        MetricRequestsRadio.IsChecked = _selectedMetric == MetricKind.Requests;

        ModelRangeCombo.ItemsSource = Enum.GetValues<ModelRange>()
            .Select(r => new RangeOption(r, r.Label()))
            .ToList();
        ModelRangeCombo.DisplayMemberPath = nameof(RangeOption.Label);
        ModelRangeCombo.SelectedItem = ((IList<RangeOption>)ModelRangeCombo.ItemsSource)
            .FirstOrDefault(o => o.Range == _selectedRange);
        _suppressSelectionEvents = false;
    }

    private void OnAnyViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        Dispatcher.BeginInvoke(RefreshDisplay);

    public void RefreshDisplay()
    {
        DevBadge.Visibility = _viewModel.DevMode.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        HeaderSpinner.Visibility = _viewModel.IsLoading || _viewModel.AppState is AppLoadState.Loading or AppLoadState.Refreshing
            ? Visibility.Visible
            : Visibility.Collapsed;

        UpdateUpdateBanner();
        UpdateMainCards();
        UpdateChartsAndBreakdown();
        UpdateQuickControls();
        UpdateFooter();
    }

    private void UpdateUpdateBanner()
    {
        var update = _updateViewModel.AvailableUpdate;
        if (update is null)
        {
            UpdateBanner.Visibility = Visibility.Collapsed;
            return;
        }

        UpdateBanner.Visibility = Visibility.Visible;
        UpdateTitleText.Text = $"Version {update.Version} is available";
        UpdateCurrentVersionText.Text = $"You have {update.CurrentVersion}";
    }

    private void UpdateMainCards()
    {
        NotConfiguredPanel.Visibility = Visibility.Collapsed;
        StatusAlertCard.Visibility = Visibility.Collapsed;
        BudgetCard.Visibility = Visibility.Collapsed;

        switch (_viewModel.AppState)
        {
            case AppLoadState.NotConfigured:
                NotConfiguredPanel.Visibility = Visibility.Visible;
                return;

            case AppLoadState.Loading when _viewModel.BudgetInfo is null:
                ShowAlert("Loading...", "Fetching your LiteLLM budget...", isError: false);
                return;

            case AppLoadState.AuthError:
                ShowAlert("Authentication failed", "Your API key was rejected. Check your API key in Settings.", isError: true);
                return;

            case AppLoadState.NetworkError:
                ShowAlert("Server unreachable", "LLM Budget Tracker could not reach your LiteLLM proxy. Check the Proxy URL and your network connection.", isError: true);
                return;

            case AppLoadState.InvalidData:
                ShowAlert("Invalid response data", "LLM Budget Tracker received incomplete or malformed budget data.", isError: true);
                return;

            case AppLoadState.UnknownError:
                ShowAlert("Something went wrong", _viewModel.ErrorMessage ?? "An unexpected error occurred.", isError: true);
                return;

            case AppLoadState.RateLimited:
                ShowAlert("Requests paused", _viewModel.ErrorMessage ?? "The server asked LLM Budget Tracker to wait before refreshing again.", isError: true);
                if (_viewModel.BudgetInfo is not null) RenderBudgetCard(_viewModel.BudgetInfo);
                return;

            case AppLoadState.Offline:
                ShowAlert("Waiting for connection…", "LLM Budget Tracker will refresh automatically once you're back online.", isError: false);
                if (_viewModel.BudgetInfo is not null) RenderBudgetCard(_viewModel.BudgetInfo);
                return;

            default:
                if (_viewModel.BudgetInfo is not null)
                {
                    RenderBudgetCard(_viewModel.BudgetInfo);
                }

                break;
        }
    }

    private void ShowAlert(string title, string message, bool isError)
    {
        StatusAlertCard.Visibility = Visibility.Visible;
        StatusAlertTitle.Text = title;
        StatusAlertTitle.Foreground = isError
            ? new SolidColorBrush(MediaColor.FromRgb(239, 68, 68))
            : (System.Windows.Media.Brush)FindResource("TextFillColorPrimaryBrush");
        StatusAlertMessage.Text = message;
    }

    private void RenderBudgetCard(BudgetInfo info)
    {
        BudgetCard.Visibility = Visibility.Visible;

        var showsRemaining = info.PopoverShowsRemaining(_viewModel.ShowRemaining);
        var pacing = _viewModel.PacingInfo;
        var accent = ParseColor(_viewModel.PacingBarHexColor);
        var accentBrush = new SolidColorBrush(accent);

        if (info.HasBudgetLimit && info.MaxBudget is not null)
        {
            BudgetHeadlineLabel.Text = showsRemaining ? "Remaining budget" : "Current spend";
            var headlineVal = showsRemaining ? info.RemainingBudget : info.Spend;
            BudgetHeadlineValue.Text = DashboardFormat.Dollars(headlineVal);

            BudgetBarContainer.Visibility = Visibility.Visible;
            BudgetBarFill.Background = accentBrush;
            UpdateBudgetBarWidth();

            var pct = info.MaxBudget.Value > 0
                ? (info.Spend / info.MaxBudget.Value * 100.0).ToString("F0", CultureInfo.InvariantCulture)
                : "0";
            BudgetSublineLeft.Text = $"Used {DashboardFormat.Dollars(info.Spend)} of {DashboardFormat.Dollars(info.MaxBudget.Value)} ({pct}%)";
            BudgetSublineRight.Text = pacing is not null
                ? $"Resets in {pacing.DaysRemaining}d"
                : info.BudgetResetAt is not null
                    ? $"Resets in {Math.Max(0, (int)Math.Floor((info.BudgetResetAt.Value - DateTimeOffset.Now).TotalDays))}d"
                    : "";

            PacingBadge.Visibility = pacing is not null ? Visibility.Visible : Visibility.Collapsed;
            PacingBadge.Background = new SolidColorBrush(MediaColor.FromArgb(35, accent.R, accent.G, accent.B));
            PacingBadgeText.Foreground = accentBrush;
            PacingBadgeText.Text = _viewModel.PacingStatus.Label();

            PacingDetailText.Text = pacing is not null
                ? $"Projected by reset: {DashboardFormat.Dollars(pacing.PredictedTotal)} • Safe daily spend: {DashboardFormat.Dollars(pacing.SafeDailySpend)}/day"
                : "";
            PacingDetailText.Visibility = pacing is not null ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            BudgetHeadlineLabel.Text = "Current spend (no personal limit)";
            BudgetHeadlineValue.Text = DashboardFormat.Dollars(info.Spend);
            BudgetBarContainer.Visibility = Visibility.Collapsed;
            PacingBadge.Visibility = Visibility.Collapsed;
            BudgetSublineLeft.Text = "No personal budget limit configured";
            BudgetSublineRight.Text = "";
            PacingDetailText.Visibility = Visibility.Collapsed;
        }

        if (info.TemporaryIncrease is not null)
        {
            TempIncreaseText.Text = info.TemporaryIncrease.IncludedText;
            TempIncreaseText.Visibility = Visibility.Visible;
        }
        else
        {
            TempIncreaseText.Visibility = Visibility.Collapsed;
        }

        var sharedText = _viewModel.SharedTeamBudgetText;
        if (!string.IsNullOrEmpty(sharedText))
        {
            SharedTeamText.Text = sharedText;
            SharedTeamText.Visibility = Visibility.Visible;
        }
        else
        {
            SharedTeamText.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateBudgetBarWidth()
    {
        if (_viewModel.BudgetInfo?.MaxBudget is not > 0) return;
        var containerWidth = BudgetBarContainer.ActualWidth > 0 ? BudgetBarContainer.ActualWidth : 416;
        var fraction = Math.Clamp(_viewModel.BudgetInfo.Spend / _viewModel.BudgetInfo.MaxBudget.Value, 0.0, 1.0);
        BudgetBarFill.Width = containerWidth * fraction;
    }

    private void UpdateChartsAndBreakdown()
    {
        if (_viewModel.DailyActivity.Count == 0 || _viewModel.AppState == AppLoadState.NotConfigured)
        {
            ActivityChartCard.Visibility = Visibility.Collapsed;
            ModelBreakdownCard.Visibility = Visibility.Collapsed;
            DetailsButtonRow.Visibility = Visibility.Collapsed;
            return;
        }

        ActivityChartCard.Visibility = Visibility.Visible;
        ModelBreakdownCard.Visibility = Visibility.Visible;
        DetailsButtonRow.Visibility = Visibility.Visible;

        // Populate model filter dropdown
        _suppressSelectionEvents = true;
        var models = new List<string> { AllModelsSentinel };
        models.AddRange(_viewModel.AvailableModelGroups);
        ModelFilterCombo.ItemsSource = models;
        if (_selectedModel is not null && models.Contains(_selectedModel))
        {
            ModelFilterCombo.SelectedItem = _selectedModel;
        }
        else
        {
            _selectedModel = null;
            ModelFilterCombo.SelectedItem = AllModelsSentinel;
        }

        _suppressSelectionEvents = false;

        RenderUnifiedChart();
        RenderModelBreakdown();
    }

    private void RenderUnifiedChart()
    {
        var ordered = _viewModel.DailyActivity
            .OrderBy(d => d.Date, StringComparer.Ordinal)
            .TakeLast(28)
            .ToList();

        var labels = ordered.Select(d => d.Date.Length >= 10 ? d.Date[5..] : d.Date).ToArray();
        var axisPaint = new SolidColorPaint(new SKColor(150, 150, 150));

        UnifiedChart.XAxes =
        [
            new Axis
            {
                Labels = labels,
                LabelsPaint = axisPaint,
                TextSize = 10,
                MinStep = Math.Max(1, labels.Length / 6)
            }
        ];

        switch (_selectedMetric)
        {
            case MetricKind.Spend:
            {
                var values = ordered.Select(d => _viewModel.MetricsFor(d, _selectedModel).Spend).ToArray();
                var maxVal = values.Length > 0 ? values.Max() : 0;
                UnifiedChart.Series =
                [
                    new ColumnSeries<double>
                    {
                        Name = "Spend",
                        Values = values,
                        Fill = new SolidColorPaint(new SKColor(59, 130, 246)),
                        MaxBarWidth = 14
                    }
                ];
                UnifiedChart.YAxes =
                [
                    new Axis
                    {
                        LabelsPaint = axisPaint,
                        TextSize = 10,
                        MinLimit = 0,
                        Labeler = v => DashboardFormat.AxisDollars(v, maxVal)
                    }
                ];
                break;
            }

            case MetricKind.Tokens:
            {
                var prompt = ordered.Select(d => (double)_viewModel.MetricsFor(d, _selectedModel).PromptTokens).ToArray();
                var completion = ordered.Select(d => (double)_viewModel.MetricsFor(d, _selectedModel).CompletionTokens).ToArray();
                var cache = ordered.Select(d => (double)_viewModel.MetricsFor(d, _selectedModel).CacheReadInputTokens).ToArray();

                UnifiedChart.Series =
                [
                    new StackedColumnSeries<double>
                    {
                        Name = "Prompt",
                        Values = prompt,
                        Fill = new SolidColorPaint(new SKColor(59, 130, 246)),
                        MaxBarWidth = 14
                    },
                    new StackedColumnSeries<double>
                    {
                        Name = "Completion",
                        Values = completion,
                        Fill = new SolidColorPaint(new SKColor(16, 185, 129)),
                        MaxBarWidth = 14
                    },
                    new StackedColumnSeries<double>
                    {
                        Name = "Cache read",
                        Values = cache,
                        Fill = new SolidColorPaint(new SKColor(245, 158, 11)),
                        MaxBarWidth = 14
                    }
                ];
                UnifiedChart.YAxes =
                [
                    new Axis
                    {
                        LabelsPaint = axisPaint,
                        TextSize = 10,
                        MinLimit = 0,
                        Labeler = FormatCompactNumber
                    }
                ];
                break;
            }

            case MetricKind.Requests:
            {
                var ok = ordered.Select(d => (double)_viewModel.MetricsFor(d, _selectedModel).SuccessfulRequests).ToArray();
                var failed = ordered.Select(d => (double)_viewModel.MetricsFor(d, _selectedModel).FailedRequests).ToArray();

                UnifiedChart.Series =
                [
                    new StackedColumnSeries<double>
                    {
                        Name = "Successful",
                        Values = ok,
                        Fill = new SolidColorPaint(new SKColor(34, 197, 94)),
                        MaxBarWidth = 14
                    },
                    new StackedColumnSeries<double>
                    {
                        Name = "Failed",
                        Values = failed,
                        Fill = new SolidColorPaint(new SKColor(239, 68, 68)),
                        MaxBarWidth = 14
                    }
                ];
                UnifiedChart.YAxes =
                [
                    new Axis
                    {
                        LabelsPaint = axisPaint,
                        TextSize = 10,
                        MinLimit = 0,
                        Labeler = FormatCompactNumber
                    }
                ];
                break;
            }
        }
    }

    private void RenderModelBreakdown()
    {
        ModelBreakdownRowsPanel.Children.Clear();
        var totals = _viewModel.ModelGroupSpendTotals(_selectedRange);
        if (totals.Count == 0)
        {
            ModelBreakdownRowsPanel.Children.Add(new TextBlock
            {
                Text = "No per-model data available",
                FontSize = 12,
                Opacity = 0.65,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                Margin = new Thickness(0, 16, 0, 16)
            });
            return;
        }

        var largest = totals.Max(t => t.Spend);
        var accentBrush = (System.Windows.Media.Brush)FindResource("AccentFillColorDefaultBrush");

        foreach (var (model, spend) in totals)
        {
            var fraction = ModelSpendScale.Fraction(spend, largest);
            var rowPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };

            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
            var nameText = new TextBlock
            {
                Text = model,
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var spendText = new TextBlock
            {
                Text = DashboardFormat.Dollars(spend),
                FontSize = 11.5,
                Opacity = 0.75,
                Margin = new Thickness(8, 0, 0, 0)
            };
            DockPanel.SetDock(spendText, Dock.Right);
            header.Children.Add(spendText);
            header.Children.Add(nameText);
            rowPanel.Children.Add(header);

            var barGrid = new Grid { Height = 6 };
            barGrid.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(MediaColor.FromArgb(40, 128, 128, 128))
            });
            barGrid.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(3),
                Background = accentBrush,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                Width = 395 * fraction
            });
            rowPanel.Children.Add(barGrid);

            ModelBreakdownRowsPanel.Children.Add(rowPanel);
        }
    }

    private void UpdateQuickControls()
    {
        DailyActivityCheckBox.IsChecked = _viewModel.DailyActivityEnabled;
        FloatingWidgetCheckBox.IsChecked = _viewModel.FloatingWidgetEnabled;
        AutoStartCheckBox.IsChecked = _autoStart.IsEnabled;
    }

    private void UpdateFooter()
    {
        LastUpdatedText.Text = string.IsNullOrEmpty(_viewModel.RelativeLastUpdated)
            ? "Not yet refreshed"
            : $"Updated {_viewModel.RelativeLastUpdated}";

        NextRefreshText.Text = _viewModel.NextRefreshMinutes is not null
            ? $"Next refresh in {_viewModel.NextRefreshMinutes} min"
            : "";
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e) => _openSettings();
    private void OnOpenDashboardClick(object sender, RoutedEventArgs e) => _openDashboard();
    private void OnQuitClick(object sender, RoutedEventArgs e) => _quitApp();

    private void OnRefreshNowClick(object sender, RoutedEventArgs e) =>
        _ = _viewModel.RefreshAsync();

    private void OnDailyActivityToggleClick(object sender, RoutedEventArgs e)
    {
        var enabled = DailyActivityCheckBox.IsChecked == true;
        _ = _viewModel.SetDailyActivityEnabledAsync(enabled);
    }

    private void OnFloatingWidgetToggleClick(object sender, RoutedEventArgs e) =>
        _viewModel.FloatingWidgetEnabled = FloatingWidgetCheckBox.IsChecked == true;

    private void OnAutoStartToggleClick(object sender, RoutedEventArgs e)
    {
        var enabled = AutoStartCheckBox.IsChecked == true;
        try
        {
            _autoStart.SetEnabled(enabled);
            QuickControlErrorText.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            QuickControlErrorText.Text = ex.Message;
            QuickControlErrorText.Visibility = Visibility.Visible;
            AutoStartCheckBox.IsChecked = !enabled;
        }
    }

    private async void OnCopyUpdateCommandClick(object sender, RoutedEventArgs e)
    {
        _updateViewModel.CopyCommands();
        CopyUpdateCommandButton.Content = "Copied!";
        await Task.Delay(2000);
        CopyUpdateCommandButton.Content = "Copy Command";
    }

    private void OnDismissUpdateClick(object sender, RoutedEventArgs e) =>
        _updateViewModel.Dismiss();

    private void OnMetricChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressSelectionEvents) return;
        _selectedMetric = MetricTokensRadio.IsChecked == true
            ? MetricKind.Tokens
            : MetricRequestsRadio.IsChecked == true
                ? MetricKind.Requests
                : MetricKind.Spend;
        _settings.SetString(StorageKeys.ChartUi.UnifiedChartMetric, _selectedMetric.ToStorageValue());
        RenderUnifiedChart();
    }

    private void OnModelFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionEvents) return;
        var item = ModelFilterCombo.SelectedItem as string;
        _selectedModel = item is null || item == AllModelsSentinel ? null : item;
        _settings.SetString(StorageKeys.ChartUi.UnifiedChartModel, _selectedModel ?? "");
        RenderUnifiedChart();
    }

    private void OnModelRangeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionEvents) return;
        if (ModelRangeCombo.SelectedItem is RangeOption opt)
        {
            _selectedRange = opt.Range;
            _settings.SetString(StorageKeys.ChartUi.ModelSpendRange, _selectedRange.ToStorageValue());
            RenderModelBreakdown();
        }
    }

    private static string FormatCompactNumber(double value) => value switch
    {
        >= 1_000_000 => $"{(value / 1_000_000.0).ToString("F1", CultureInfo.InvariantCulture)}M",
        >= 1_000 => $"{(value / 1_000.0).ToString("F1", CultureInfo.InvariantCulture)}K",
        _ => value.ToString("F0", CultureInfo.InvariantCulture)
    };

    private static MediaColor ParseColor(string hex)
    {
        try
        {
            return (MediaColor)MediaColorConverter.ConvertFromString(hex);
        }
        catch
        {
            return MediaColor.FromRgb(107, 114, 128);
        }
    }

    private sealed record RangeOption(ModelRange Range, string Label);
}
