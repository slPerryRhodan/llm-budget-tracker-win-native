using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LLMBudgetTracker.App.Controls;
using LLMBudgetTracker.App.Services;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;
using LLMBudgetTracker.Core.ViewModels;
using Microsoft.Win32;
using SkiaSharp;
using MediaColor = System.Windows.Media.Color;
using MediaColorConverter = System.Windows.Media.ColorConverter;

namespace LLMBudgetTracker.App.Views;

public partial class PopoverWindow : Window
{
    private const string AllModelsSentinel = "All Models";

    private readonly BudgetViewModel _viewModel;
    private readonly AntigravityViewModel _antigravityViewModel;
    private readonly UpdateViewModel _updateViewModel;
    private readonly ISettingsStore _settings;
    private readonly IAutoStartService _autoStart;
    private readonly Action _openSettings;
    private readonly Action<ProviderKind?> _openDashboard;
    private readonly Action _quitApp;

    private bool _suppressSelectionEvents = true;
    private MetricKind _selectedMetric;
    private string? _selectedModel;
    private ModelRange _selectedRange;
    private bool _agVariantsExpanded;
    private bool _refreshPending;
    private readonly HashSet<string> _expandedUnusedGroups = new(StringComparer.OrdinalIgnoreCase);

    public PopoverWindow(
        BudgetViewModel viewModel,
        AntigravityViewModel antigravityViewModel,
        UpdateViewModel updateViewModel,
        ISettingsStore settings,
        IAutoStartService autoStart,
        Action openSettings,
        Action<ProviderKind?> openDashboard,
        Action quitApp)
    {
        _viewModel = viewModel;
        _antigravityViewModel = antigravityViewModel;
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
        _antigravityViewModel.PropertyChanged += OnAnyViewModelPropertyChanged;
        _updateViewModel.PropertyChanged += OnAnyViewModelPropertyChanged;
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
        Deactivated += (_, _) => Hide();
        Closed += (_, _) =>
        {
            _viewModel.PropertyChanged -= OnAnyViewModelPropertyChanged;
            _antigravityViewModel.PropertyChanged -= OnAnyViewModelPropertyChanged;
            _updateViewModel.PropertyChanged -= OnAnyViewModelPropertyChanged;
            SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
        };

        RefreshDisplay();
    }

    private void InitializeControls()
    {
        _suppressSelectionEvents = true;
        MetricSpendRadio.IsChecked = _selectedMetric == MetricKind.Spend;
        MetricTokensRadio.IsChecked = _selectedMetric == MetricKind.Tokens;
        MetricRequestsRadio.IsChecked = _selectedMetric == MetricKind.Requests;

        RangeThisMonthRadio.IsChecked = _selectedRange == ModelRange.ThisMonth;
        RangeLast28DaysRadio.IsChecked = _selectedRange == ModelRange.Last28;
        RangeThisWeekRadio.IsChecked = _selectedRange == ModelRange.ThisWeek;
        RangeLastWeekRadio.IsChecked = _selectedRange == ModelRange.LastWeek;
        _suppressSelectionEvents = false;
    }

    private void OnAnyViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        ScheduleRefresh();

    private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General)
        {
            ScheduleRefresh();
        }
    }

    private void ScheduleRefresh()
    {
        if (_refreshPending) return;
        _refreshPending = true;
        Dispatcher.BeginInvoke(() =>
        {
            _refreshPending = false;
            if (!IsVisible) return;
            RefreshDisplay();
        });
    }

    private ProviderKind ResolveEffectiveProvider()
    {
        if (_viewModel.LiteLLMEnabled && _antigravityViewModel.IsEnabled)
        {
            return _viewModel.ActiveProviderTab;
        }

        if (_antigravityViewModel.IsEnabled)
        {
            return ProviderKind.Antigravity;
        }

        return ProviderKind.LiteLLM;
    }

    public void RefreshDisplay()
    {
        DevBadge.Visibility = _viewModel.DevMode.IsEnabled ? Visibility.Visible : Visibility.Collapsed;

        var activeProvider = ResolveEffectiveProvider();
        var bothEnabled = _viewModel.LiteLLMEnabled && _antigravityViewModel.IsEnabled;
        ProviderSwitcherBorder.Visibility = bothEnabled ? Visibility.Visible : Visibility.Collapsed;

        _suppressSelectionEvents = true;
        ProviderLiteLLMRadio.IsChecked = activeProvider == ProviderKind.LiteLLM;
        ProviderAntigravityRadio.IsChecked = activeProvider == ProviderKind.Antigravity;
        _suppressSelectionEvents = false;

        LiteLLMContentPanel.Visibility = activeProvider == ProviderKind.LiteLLM ? Visibility.Visible : Visibility.Collapsed;
        AntigravityContentPanel.Visibility = activeProvider == ProviderKind.Antigravity ? Visibility.Visible : Visibility.Collapsed;

        var loading = activeProvider == ProviderKind.Antigravity
            ? _antigravityViewModel.IsLoading || _antigravityViewModel.AppState is AppLoadState.Loading or AppLoadState.Refreshing
            : _viewModel.IsLoading || _viewModel.AppState is AppLoadState.Loading or AppLoadState.Refreshing;
        HeaderSpinner.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;

        UpdateUpdateBanner();
        if (activeProvider == ProviderKind.Antigravity)
        {
            UpdateAntigravitySection();
        }
        else
        {
            UpdateMainCards();
            UpdateChartsAndBreakdown();
        }

        UpdateActionButtonsAndHints();
        UpdateFooter();
    }

    private void UpdateAntigravitySection()
    {
        AgStatusAlertCard.Visibility = Visibility.Collapsed;
        AgModelHeaderCard.Visibility = Visibility.Collapsed;
        AgGroupsPanel.Children.Clear();
        AgTrendCard.Visibility = Visibility.Collapsed;

        var snap = _antigravityViewModel.Snapshot;
        switch (_antigravityViewModel.AppState)
        {
            case AppLoadState.NotConfigured:
                ShowAgAlert(
                    "Antigravity CLI not detected",
                    _antigravityViewModel.ErrorMessage ?? "Install `agy` or set the executable path in Settings.",
                    isError: false);
                return;
            case AppLoadState.Loading when snap is null:
                ShowAgAlert("Loading...", "Querying `agy usage --json`...", isError: false);
                return;
            case AppLoadState.AuthError:
                ShowAgAlert("Not signed in", _antigravityViewModel.ErrorMessage ?? "Run `agy login` in a terminal, then click Refresh now.", isError: true);
                return;
            case AppLoadState.NetworkError or AppLoadState.InvalidData or AppLoadState.UnknownError when snap is null:
                ShowAgAlert("Could not load Antigravity usage", _antigravityViewModel.ErrorMessage ?? "Unexpected CLI error.", isError: true);
                return;
        }

        if (snap is null) return;

        // Active CLI model header + on-demand model variants drawer
        AgModelHeaderCard.Visibility = Visibility.Visible;
        AgActiveModelText.Text = string.IsNullOrWhiteSpace(snap.ActiveModel)
            ? "Default (CLI managed)"
            : snap.ActiveModel;
        AgVariantsToggleButton.Content = _agVariantsExpanded ? "Hide variants" : "Model variants";
        AgVariantsDrawer.Visibility = _agVariantsExpanded ? Visibility.Visible : Visibility.Collapsed;
        if (_agVariantsExpanded)
        {
            RenderAgVariantsDrawer();
        }

        if (snap.Groups.Count == 0 && !string.IsNullOrWhiteSpace(snap.InformationalSummary))
        {
            ShowAgAlert("Account Quota Summary", snap.InformationalSummary, isError: false);
        }

        var isDark = ThemeHelper.IsDarkAppTheme(this);
        var now = DateTimeOffset.Now;

        foreach (var group in snap.Groups)
        {
            // Render 100%-unused non-Gemini groups as compact collapsed rows until used (or clicked to inspect)
            var isCompactUnused = group.IsUnused && !group.IsGeminiGroup && !_expandedUnusedGroups.Contains(group.Name);
            if (isCompactUnused)
            {
                AgGroupsPanel.Children.Add(BuildCollapsedUnusedGroupCard(group));
            }
            else
            {
                AgGroupsPanel.Children.Add(BuildFullQuotaGroupCard(group, now, isDark));
            }
        }

        RenderAgTrendChart(isDark);
    }

    private void ShowAgAlert(string title, string message, bool isError)
    {
        AgStatusAlertCard.Visibility = Visibility.Visible;
        AgStatusAlertTitle.Text = title;
        AgStatusAlertTitle.Foreground = isError
            ? new SolidColorBrush(MediaColor.FromRgb(239, 68, 68))
            : (System.Windows.Media.Brush)FindResource("TextFillColorPrimaryBrush");
        AgStatusAlertMessage.Text = message;
    }

    private Border BuildCollapsedUnusedGroupCard(AntigravityQuotaGroup group)
    {
        var card = new Border
        {
            Style = (Style)FindResource("CardBorderStyle"),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 10)
        };

        var dock = new DockPanel();
        var expandBtn = new System.Windows.Controls.Button
        {
            Content = "Show",
            Style = (Style)FindResource("TextLinkButtonStyle"),
            VerticalAlignment = VerticalAlignment.Center
        };
        expandBtn.Click += (_, _) =>
        {
            _expandedUnusedGroups.Add(group.Name);
            UpdateAntigravitySection();
        };
        DockPanel.SetDock(expandBtn, Dock.Right);
        dock.Children.Add(expandBtn);

        var statusBadge = new Border
        {
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(7, 2, 7, 2),
            Margin = new Thickness(0, 0, 8, 0),
            Background = new SolidColorBrush(MediaColor.FromArgb(34, 34, 197, 94)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "100% Ready",
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(MediaColor.FromRgb(34, 197, 94))
            }
        };
        DockPanel.SetDock(statusBadge, Dock.Right);
        dock.Children.Add(statusBadge);

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new TextBlock
        {
            Text = group.Name,
            FontWeight = FontWeights.SemiBold,
            FontSize = 12.5
        });
        if (group.Models.Count > 0)
        {
            left.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", group.Models),
                FontSize = 11,
                Opacity = 0.65,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        dock.Children.Add(left);
        card.Child = dock;
        return card;
    }

    private Border BuildFullQuotaGroupCard(AntigravityQuotaGroup group, DateTimeOffset now, bool isDark)
    {
        var worstStatus = group.Buckets
            .Select(b => _antigravityViewModel.GetPacing(b.Id)?.Status ?? PacingStatus.UnderPace)
            .OrderByDescending(s => s switch
            {
                PacingStatus.OverPace => 4,
                PacingStatus.NearLimit => 3,
                PacingStatus.OnTrack => 2,
                PacingStatus.UnderPace => 1,
                _ => 0
            })
            .FirstOrDefault();

        var accent = ParseColor(worstStatus.HexColor());
        var card = new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 10),
            Background = group.IsGeminiGroup
                ? new SolidColorBrush(MediaColor.FromArgb(isDark ? (byte)20 : (byte)22, accent.R, accent.G, accent.B))
                : (System.Windows.Media.Brush)FindResource("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = group.IsGeminiGroup
                ? new SolidColorBrush(MediaColor.FromArgb(isDark ? (byte)52 : (byte)70, accent.R, accent.G, accent.B))
                : (System.Windows.Media.Brush)FindResource("CardStrokeColorDefaultBrush")
        };

        var stack = new StackPanel();

        // Group header
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        if (group.IsUnused && !group.IsGeminiGroup)
        {
            var collapseBtn = new System.Windows.Controls.Button
            {
                Content = "Collapse",
                Style = (Style)FindResource("TextLinkButtonStyle"),
                VerticalAlignment = VerticalAlignment.Center
            };
            collapseBtn.Click += (_, _) =>
            {
                _expandedUnusedGroups.Remove(group.Name);
                UpdateAntigravitySection();
            };
            DockPanel.SetDock(collapseBtn, Dock.Right);
            header.Children.Add(collapseBtn);
        }

        header.Children.Add(new TextBlock
        {
            Text = group.Name,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        stack.Children.Add(header);

        // Quota buckets (5h, weekly)
        foreach (var bucket in group.Buckets)
        {
            var pacing = _antigravityViewModel.GetPacing(bucket.Id) ?? AntigravityPacing.Make(bucket, now);
            var bAccent = ParseColor(pacing.Status.HexColor());
            var bTextAccent = ResolveHeroTextColor(bAccent, isDark);

            var bucketPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };

            var topRow = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
            var badge = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 3, 8, 3),
                Background = new SolidColorBrush(MediaColor.FromArgb(isDark ? (byte)42 : (byte)34, bAccent.R, bAccent.G, bAccent.B)),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = bucket.IsUnused ? "Ready" : pacing.Status.Label(),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(bTextAccent)
                }
            };
            DockPanel.SetDock(badge, Dock.Right);
            topRow.Children.Add(badge);

            var metricLeft = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var showRem = _viewModel.ShowRemaining;
            metricLeft.Children.Add(new TextBlock
            {
                Text = bucket.FormatPercent(showRem),
                FontSize = 22,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(bTextAccent),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(new TextBlock
            {
                Text = showRem ? $"{bucket.ShortWindowLabel} left" : $"{bucket.ShortWindowLabel} used",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold
            });
            titleStack.Children.Add(new TextBlock
            {
                Text = bucket.FormatResetCountdown(now),
                FontSize = 11,
                Opacity = 0.65
            });
            metricLeft.Children.Add(titleStack);
            topRow.Children.Add(metricLeft);
            bucketPanel.Children.Add(topRow);

            var bar = new BudgetBarControl { Margin = new Thickness(0, 2, 0, 2) };
            bar.Update(pacing, pacing.Status.HexColor(), isDark);
            bucketPanel.Children.Add(bar);

            bucketPanel.Children.Add(new TextBlock
            {
                Text = pacing.SummarySentence(now),
                FontSize = 11,
                Opacity = 0.72,
                TextWrapping = TextWrapping.Wrap
            });

            stack.Children.Add(bucketPanel);
        }

        // Model chips from group.description
        if (group.Models.Count > 0)
        {
            var chips = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
            var chipBg = new SolidColorBrush(isDark ? MediaColor.FromArgb(30, 255, 255, 255) : MediaColor.FromArgb(18, 15, 23, 42));
            foreach (var modelName in group.Models)
            {
                chips.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(7, 2, 7, 2),
                    Margin = new Thickness(0, 0, 5, 4),
                    Background = chipBg,
                    Child = new TextBlock
                    {
                        Text = modelName,
                        FontSize = 10.5,
                        Opacity = 0.85
                    }
                });
            }

            stack.Children.Add(chips);
        }

        card.Child = stack;
        return card;
    }

    private void RenderAgVariantsDrawer()
    {
        AgVariantsListPanel.Children.Clear();
        if (_antigravityViewModel.IsLoadingModels)
        {
            AgVariantsStatusText.Text = "Loading model variants from `agy models`...";
            AgVariantsStatusText.Visibility = Visibility.Visible;
            return;
        }

        if (!string.IsNullOrWhiteSpace(_antigravityViewModel.ModelsError))
        {
            AgVariantsStatusText.Text = _antigravityViewModel.ModelsError;
            AgVariantsStatusText.Visibility = Visibility.Visible;
            return;
        }

        AgVariantsStatusText.Visibility = Visibility.Collapsed;
        var grouped = _antigravityViewModel.AvailableModels
            .GroupBy(m => m.Family, StringComparer.OrdinalIgnoreCase);

        foreach (var grp in grouped)
        {
            var efforts = grp.Where(m => !string.IsNullOrWhiteSpace(m.EffortLevel))
                .Select(m => m.EffortLevel!)
                .ToList();
            var label = efforts.Count > 0
                ? $"{grp.Key}: {string.Join(", ", efforts)}"
                : grp.Key;
            AgVariantsListPanel.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11,
                Opacity = 0.82,
                Margin = new Thickness(0, 1, 0, 2),
                TextWrapping = TextWrapping.Wrap
            });
        }
    }

    private void RenderAgTrendChart(bool isDark)
    {
        var cutoff = DateTimeOffset.UtcNow.AddHours(-24);
        var entries = _antigravityViewModel.History
            .Where(h => h.CapturedAtUtc >= cutoff)
            .OrderBy(h => h.CapturedAtUtc)
            .ToList();

        if (entries.Count < 2)
        {
            AgTrendCard.Visibility = Visibility.Collapsed;
            return;
        }

        AgTrendCard.Visibility = Visibility.Visible;
        var h5Points = new List<DateTimePoint>();
        var wkPoints = new List<DateTimePoint>();

        foreach (var e in entries)
        {
            var localDt = e.CapturedAtUtc.ToLocalTime().DateTime;
            if (e.RemainingFractions.TryGetValue(FloatingMetricKeys.Gemini5h, out var h5))
            {
                h5Points.Add(new DateTimePoint(localDt, Math.Round(h5 * 100.0, 1)));
            }

            if (e.RemainingFractions.TryGetValue(FloatingMetricKeys.GeminiWeekly, out var wk))
            {
                wkPoints.Add(new DateTimePoint(localDt, Math.Round(wk * 100.0, 1)));
            }
        }

        var series = new List<ISeries>();
        if (h5Points.Count >= 2)
        {
            series.Add(new LineSeries<DateTimePoint>
            {
                Name = "Gemini 5h",
                Values = h5Points,
                Fill = null,
                GeometrySize = 0,
                Stroke = new SolidColorPaint(new SKColor(34, 197, 94), 2)
            });
        }

        if (wkPoints.Count >= 2)
        {
            series.Add(new LineSeries<DateTimePoint>
            {
                Name = "Gemini Weekly",
                Values = wkPoints,
                Fill = null,
                GeometrySize = 0,
                Stroke = new SolidColorPaint(new SKColor(139, 92, 246), 2)
            });
        }

        AgTrendChart.Series = series;
        AgTrendChart.XAxes =
        [
            new DateTimeAxis(TimeSpan.FromHours(4), d => d.ToString("HH:mm", CultureInfo.InvariantCulture))
            {
                TextSize = 10,
                LabelsPaint = new SolidColorPaint(isDark ? new SKColor(180, 185, 195) : new SKColor(90, 95, 105))
            }
        ];
        AgTrendChart.YAxes =
        [
            new Axis
            {
                MinLimit = 0,
                MaxLimit = 100,
                TextSize = 10,
                Labeler = v => $"{v:F0}%",
                LabelsPaint = new SolidColorPaint(isDark ? new SKColor(180, 185, 195) : new SKColor(90, 95, 105))
            }
        ];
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

        var installing = _updateViewModel.IsInstalling;
        InstallUpdateButton.IsEnabled = !installing;
        InstallUpdateButton.Content = installing
            ? "Installing…"
            : (update.CanAutoInstall ? "Install Update" : "Open Release");
        DismissUpdateButton.IsEnabled = !installing;
        DismissUpdateButton.Visibility = installing ? Visibility.Collapsed : Visibility.Visible;

        if (installing)
        {
            UpdateInstallProgressBar.Visibility = Visibility.Visible;
            if (_updateViewModel.InstallProgress is double progress)
            {
                UpdateInstallProgressBar.IsIndeterminate = false;
                UpdateInstallProgressBar.Value = progress;
            }
            else
            {
                UpdateInstallProgressBar.IsIndeterminate = true;
            }
        }
        else
        {
            UpdateInstallProgressBar.Visibility = Visibility.Collapsed;
        }

        if (!string.IsNullOrWhiteSpace(_updateViewModel.StatusMessage))
        {
            UpdateDescriptionText.Text = _updateViewModel.StatusMessage;
            UpdateDescriptionText.Foreground = _updateViewModel.IsStatusError
                ? new SolidColorBrush(MediaColor.FromRgb(239, 68, 68))
                : (System.Windows.Media.Brush)FindResource("TextFillColorPrimaryBrush");
        }
        else
        {
            UpdateDescriptionText.Text = update.CanAutoInstall
                ? "Downloads the official installer from GitHub, verifies SHA-256, and updates automatically."
                : "Open GitHub Releases to download the latest version for your architecture.";
            UpdateDescriptionText.Foreground = (System.Windows.Media.Brush)FindResource("TextFillColorPrimaryBrush");
        }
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

        var isDark = ThemeHelper.IsDarkAppTheme(this);
        var showsRemaining = info.PopoverShowsRemaining(_viewModel.ShowRemaining);
        var pacing = _viewModel.PacingInfo;
        var statusHex = ResolveCardStatusHex(info, pacing);
        var accent = ParseColor(statusHex);
        var accentBrush = new SolidColorBrush(accent);
        var textAccent = ResolveHeroTextColor(accent, isDark);
        var textAccentBrush = new SolidColorBrush(textAccent);

        // Translucent status-tinted card fill & border matching the macOS BudgetCard
        BudgetCard.Background = new SolidColorBrush(MediaColor.FromArgb(isDark ? (byte)20 : (byte)22, accent.R, accent.G, accent.B));
        BudgetCard.BorderBrush = new SolidColorBrush(MediaColor.FromArgb(isDark ? (byte)52 : (byte)70, accent.R, accent.G, accent.B));

        // Hero headline
        BudgetHeadlineLabel.Text = showsRemaining && info.HasBudgetLimit ? "Remaining" : "Spent";
        var headlineVal = showsRemaining && info.HasBudgetLimit ? info.RemainingBudget : info.Spend;
        BudgetHeadlineValue.Text = DashboardFormat.Dollars(headlineVal);
        BudgetHeadlineValue.Foreground = info.HasBudgetLimit
            ? textAccentBrush
            : (System.Windows.Media.Brush)FindResource("TextFillColorPrimaryBrush");

        // Reset subline
        if (info.BudgetResetAt is not null)
        {
            var days = Math.Max(0, (int)Math.Floor((info.BudgetResetAt.Value - DateTimeOffset.Now).TotalDays));
            BudgetResetText.Text = $"Resets in {days}d";
            BudgetResetText.Visibility = Visibility.Visible;
        }
        else
        {
            BudgetResetText.Visibility = Visibility.Collapsed;
        }

        // Status pill
        if (pacing is not null)
        {
            PacingBadge.Visibility = Visibility.Visible;
            PacingBadge.Background = new SolidColorBrush(MediaColor.FromArgb(isDark ? (byte)42 : (byte)36, accent.R, accent.G, accent.B));
            PacingBadgeIcon.Foreground = textAccentBrush;
            PacingBadgeIcon.Text = StatusIconGlyph(pacing.Status);
            PacingBadgeText.Foreground = textAccentBrush;
            PacingBadgeText.Text = pacing.Status.Label();
        }
        else
        {
            PacingBadge.Visibility = Visibility.Collapsed;
        }

        // Multi-marker pacing bar & Action insight card
        if (pacing is not null)
        {
            PacingBarSection.Visibility = Visibility.Visible;
            FallbackBudgetText.Visibility = Visibility.Collapsed;

            PacingBarControl.Update(pacing, statusHex, isDark);

            LegendSpentSwatch.Background = accentBrush;
            LegendSpentText.Text = $"Spent: {PacingInfo.LegendCurrency(pacing.Spend)}";
            LegendOptimumText.Text = $"Optimum: {PacingInfo.LegendCurrency(pacing.ExpectedUse)}";
            LegendMaxText.Text = $"Max: {PacingInfo.LegendCurrency(pacing.MaxBudget)}";
            ForecastSentenceText.Text = pacing.ForecastSentence;

            ActionInsightBorder.Background = new SolidColorBrush(isDark
                ? MediaColor.FromArgb(52, 0, 0, 0)
                : MediaColor.FromArgb(16, 0, 0, 0));
            InsightIconText.Foreground = textAccentBrush;
            OptimumDailySpendText.Text = $"Optimum daily spend: {DashboardFormat.Dollars(pacing.SafeDailySpend)}/day";
            PacingWarningText.Text = pacing.WarningSentence();
        }
        else
        {
            PacingBarSection.Visibility = Visibility.Collapsed;
            FallbackBudgetText.Visibility = Visibility.Visible;

            if (info.HasBudgetLimit)
            {
                FallbackBudgetText.Text = info.RemainingBudget <= 0
                    ? "You have reached your budget cap."
                    : $"{DashboardFormat.Dollars(info.RemainingBudget)} still available before reset.";
            }
            else if (!string.IsNullOrEmpty(_viewModel.SharedTeamBudgetText))
            {
                FallbackBudgetText.Text = $"No personal limit. {_viewModel.SharedTeamBudgetText}";
            }
            else
            {
                FallbackBudgetText.Text = "No budget limit configured. Usage is available, but remaining budget and pacing are not.";
            }
        }

        if (info.TemporaryIncrease is not null && info.HasBudgetLimit)
        {
            TempIncreaseText.Text = info.TemporaryIncrease.IncludedText;
            TempIncreaseText.Visibility = Visibility.Visible;
        }
        else
        {
            TempIncreaseText.Visibility = Visibility.Collapsed;
        }

        var sharedText = _viewModel.SharedTeamBudgetText;
        if (!string.IsNullOrEmpty(sharedText) && info.HasBudgetLimit)
        {
            SharedTeamText.Text = sharedText;
            SharedTeamText.Visibility = Visibility.Visible;
        }
        else
        {
            SharedTeamText.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateChartsAndBreakdown()
    {
        if (_viewModel.DailyActivity.Count == 0 || _viewModel.AppState == AppLoadState.NotConfigured)
        {
            ActivityChartCard.Visibility = Visibility.Collapsed;
            ModelBreakdownCard.Visibility = Visibility.Collapsed;
            DetailsButton.Visibility = Visibility.Collapsed;
            return;
        }

        ActivityChartCard.Visibility = Visibility.Visible;
        ModelBreakdownCard.Visibility = Visibility.Visible;
        DetailsButton.Visibility = Visibility.Visible;

        _suppressSelectionEvents = true;
        var models = new List<string> { AllModelsSentinel };
        models.AddRange(_viewModel.AvailableModelGroups);
        ModelFilterCombo.ItemsSource = models;
        ModelFilterCombo.Visibility = _viewModel.AvailableModelGroups.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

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
        var isDark = ThemeHelper.IsDarkAppTheme(this);
        ActivityChart.Update(
            metric: _selectedMetric,
            dailyActivity: _viewModel.DailyActivity,
            selectedModel: _selectedModel,
            metricsSelector: _viewModel.MetricsFor,
            safeSpendLine: _viewModel.SafeSpendLine,
            currentPeriodStart: _viewModel.CurrentPeriodStart,
            isDarkTheme: isDark);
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
                Margin = new Thickness(0, 20, 0, 20)
            });
            return;
        }

        var largest = totals.Max(t => t.Spend);
        var isDark = ThemeHelper.IsDarkAppTheme(this);
        var barBrush = new SolidColorBrush(MediaColor.FromRgb(59, 130, 246));
        var trackBrush = new SolidColorBrush(isDark
            ? MediaColor.FromArgb(38, 255, 255, 255)
            : MediaColor.FromArgb(28, 0, 0, 0));

        foreach (var (model, spend) in totals)
        {
            var fraction = Math.Clamp(ModelSpendScale.Fraction(spend, largest), 0.0, 1.0);
            var rowPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 9) };

            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var spendText = new TextBlock
            {
                Text = DashboardFormat.Dollars(spend),
                FontSize = 11.5,
                Opacity = 0.72,
                Margin = new Thickness(8, 0, 0, 0)
            };
            DockPanel.SetDock(spendText, Dock.Right);
            header.Children.Add(spendText);

            var nameText = new TextBlock
            {
                Text = model,
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            header.Children.Add(nameText);
            rowPanel.Children.Add(header);

            // Proportional Grid so the capsule bar always scales cleanly across full available width
            var barGrid = new Grid { Height = 6 };
            barGrid.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(3),
                Background = trackBrush
            });

            if (fraction > 0.001)
            {
                var fillGrid = new Grid();
                fillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(fraction, GridUnitType.Star) });
                fillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0, 1.0 - fraction), GridUnitType.Star) });

                var fillBar = new Border
                {
                    CornerRadius = new CornerRadius(3),
                    Background = barBrush
                };
                Grid.SetColumn(fillBar, 0);
                fillGrid.Children.Add(fillBar);
                barGrid.Children.Add(fillGrid);
            }

            rowPanel.Children.Add(barGrid);
            ModelBreakdownRowsPanel.Children.Add(rowPanel);
        }
    }

    private void UpdateActionButtonsAndHints()
    {
        var widgetEnabled = _viewModel.FloatingWidgetEnabled;
        FloatingWidgetButtonText.Text = widgetEnabled ? "Floating Bar: On" : "Floating Bar";
        FloatingWidgetToggleButton.Background = widgetEnabled
            ? new SolidColorBrush(MediaColor.FromArgb(46, 59, 130, 246))
            : new SolidColorBrush(MediaColor.FromArgb(28, 136, 136, 136));
        FloatingWidgetToggleButton.Foreground = widgetEnabled
            ? new SolidColorBrush(MediaColor.FromRgb(96, 165, 250))
            : (System.Windows.Media.Brush)FindResource("TextFillColorSecondaryBrush");

        var activeProvider = ResolveEffectiveProvider();
        var isNotConfigured = activeProvider == ProviderKind.Antigravity
            ? _antigravityViewModel.AppState == AppLoadState.NotConfigured
            : _viewModel.AppState == AppLoadState.NotConfigured;

        ActionButtonsRow.Visibility = isNotConfigured ? Visibility.Collapsed : Visibility.Visible;
        if (activeProvider == ProviderKind.Antigravity)
        {
            DetailsButton.Visibility = _antigravityViewModel.Snapshot is not null ? Visibility.Visible : Visibility.Collapsed;
        }

        var showDailyHint = activeProvider == ProviderKind.LiteLLM && !isNotConfigured && !_viewModel.DailyActivityEnabled;
        var showAutoStartHint = !isNotConfigured && !_autoStart.IsEnabled;

        DailyActivityHintCard.Visibility = showDailyHint ? Visibility.Visible : Visibility.Collapsed;
        AutoStartHintCard.Visibility = showAutoStartHint ? Visibility.Visible : Visibility.Collapsed;
        MoreOptionsSection.Visibility = showDailyHint || showAutoStartHint ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateFooter()
    {
        var activeProvider = ResolveEffectiveProvider();
        var rel = activeProvider == ProviderKind.Antigravity
            ? _antigravityViewModel.RelativeLastUpdated
            : _viewModel.RelativeLastUpdated;

        LastUpdatedText.Text = string.IsNullOrEmpty(rel)
            ? "Updated: not yet"
            : $"Updated: {rel}";

        NextRefreshText.Text = _viewModel.NextRefreshMinutes is not null
            ? $"Next refresh in: {_viewModel.NextRefreshMinutes} min"
            : "";
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e) => _openSettings();
    private void OnOpenDashboardClick(object sender, RoutedEventArgs e) => _openDashboard(ResolveEffectiveProvider());
    private void OnQuitClick(object sender, RoutedEventArgs e) => _quitApp();

    private void OnRefreshNowClick(object sender, RoutedEventArgs e) =>
        _ = _viewModel.RefreshAllAsync();

    private void OnProviderTabChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressSelectionEvents) return;
        _viewModel.ActiveProviderTab = ProviderAntigravityRadio.IsChecked == true
            ? ProviderKind.Antigravity
            : ProviderKind.LiteLLM;
        RefreshDisplay();
    }

    private void OnToggleAgVariantsClick(object sender, RoutedEventArgs e)
    {
        _agVariantsExpanded = !_agVariantsExpanded;
        if (_agVariantsExpanded && _antigravityViewModel.AvailableModels.Count == 0 && !_antigravityViewModel.IsLoadingModels)
        {
            _ = _antigravityViewModel.LoadModelsAsync();
        }

        UpdateAntigravitySection();
    }

    private void OnFloatingWidgetToggleClick(object sender, RoutedEventArgs e) =>
        _viewModel.FloatingWidgetEnabled = !_viewModel.FloatingWidgetEnabled;

    private void OnEnableDailyActivityClick(object sender, RoutedEventArgs e) =>
        _ = _viewModel.SetDailyActivityEnabledAsync(true);

    private void OnEnableAutoStartClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _autoStart.SetEnabled(true);
            QuickControlErrorText.Visibility = Visibility.Collapsed;
            UpdateActionButtonsAndHints();
        }
        catch (Exception ex)
        {
            QuickControlErrorText.Text = ex.Message;
            QuickControlErrorText.Visibility = Visibility.Visible;
        }
    }

    private async void OnInstallUpdateClick(object sender, RoutedEventArgs e)
    {
        await _updateViewModel.InstallUpdateAsync();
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

    private void OnModelRangeChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressSelectionEvents) return;
        _selectedRange = RangeLast28DaysRadio.IsChecked == true
            ? ModelRange.Last28
            : RangeThisWeekRadio.IsChecked == true
                ? ModelRange.ThisWeek
                : RangeLastWeekRadio.IsChecked == true
                    ? ModelRange.LastWeek
                    : ModelRange.ThisMonth;
        _settings.SetString(StorageKeys.ChartUi.ModelSpendRange, _selectedRange.ToStorageValue());
        RenderModelBreakdown();
    }

    private static string ResolveCardStatusHex(BudgetInfo info, PacingInfo? pacing)
    {
        if (pacing is not null) return pacing.Status.HexColor();
        if (info.MaxBudget is > 0)
        {
            var pct = info.Spend / info.MaxBudget.Value;
            if (pct > 0.90) return "#EF4444";
            if (pct > 0.75) return "#F97316";
            return "#22C55E";
        }

        return "#6B7280";
    }

    private static MediaColor ResolveHeroTextColor(MediaColor accent, bool isDark)
    {
        if (isDark)
        {
            if (accent is { R: 34, G: 197, B: 94 }) return MediaColor.FromRgb(52, 211, 102);
            if (accent is { R: 234, G: 179, B: 8 }) return MediaColor.FromRgb(250, 204, 21);
            return accent;
        }

        // Slightly deepen bright colors in light mode for crisp readability
        if (accent is { R: 34, G: 197, B: 94 }) return MediaColor.FromRgb(22, 163, 74);
        if (accent is { R: 234, G: 179, B: 8 }) return MediaColor.FromRgb(161, 98, 7);
        if (accent is { R: 249, G: 115, B: 22 }) return MediaColor.FromRgb(234, 88, 12);
        return accent;
    }

    private static string StatusIconGlyph(PacingStatus status) => status switch
    {
        PacingStatus.UnderPace => "\uE73E", // CheckMark
        PacingStatus.OnTrack => "\uE7B3",   // View / Eye
        PacingStatus.NearLimit => "\uE7BA", // Warning
        PacingStatus.OverPace => "\uEA39",  // ErrorBadge
        _ => "\uE9CE"                       // Unknown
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
}
