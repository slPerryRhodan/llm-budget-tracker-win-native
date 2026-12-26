using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LLMBudgetTracker.App.Services;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;
using LLMBudgetTracker.Core.ViewModels;
using Microsoft.Win32;
using SkiaSharp;
using MediaColor = System.Windows.Media.Color;

namespace LLMBudgetTracker.App.Views;

public partial class DashboardWindow : Window
{
    private readonly BudgetViewModel _viewModel;
    private readonly AntigravityViewModel _antigravityViewModel;
    private ProviderKind _activeProvider;
    private ModelRange _selectedRange = ModelRange.ThisMonth;
    private int _agRangeHours = 24 * 7;
    private bool _suppressSelection;
    private IReadOnlyList<DailyCostRow> _currentRows = [];
    private IReadOnlyList<AntigravityHistoryEntry> _currentAgEntries = [];

    public DashboardWindow(
        BudgetViewModel viewModel,
        AntigravityViewModel antigravityViewModel,
        ISettingsStore settings)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _antigravityViewModel = antigravityViewModel;
        WindowBoundsPersistence.ConfigureDashboardWindow(this, settings);

        _activeProvider = _viewModel.LiteLLMEnabled && _antigravityViewModel.IsEnabled
            ? _viewModel.ActiveProviderTab
            : _antigravityViewModel.IsEnabled
                ? ProviderKind.Antigravity
                : ProviderKind.LiteLLM;

        SetupProviderCombo();
        SetupRangeCombo();

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _antigravityViewModel.PropertyChanged += OnAntigravityPropertyChanged;
        Closed += (_, _) =>
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _antigravityViewModel.PropertyChanged -= OnAntigravityPropertyChanged;
        };

        RefreshDashboard();
    }

    public void SelectProvider(ProviderKind provider)
    {
        if (provider == ProviderKind.Antigravity && !_antigravityViewModel.IsEnabled) return;
        if (provider == ProviderKind.LiteLLM && !_viewModel.LiteLLMEnabled) return;
        _activeProvider = provider;
        SetupProviderCombo();
        SetupRangeCombo();
        RefreshDashboard();
    }

    private void SetupProviderCombo()
    {
        _suppressSelection = true;
        var both = _viewModel.LiteLLMEnabled && _antigravityViewModel.IsEnabled;
        ProviderCombo.Visibility = both ? Visibility.Visible : Visibility.Collapsed;
        var items = new[]
        {
            new ProviderOption(ProviderKind.LiteLLM, "LiteLLM Proxy"),
            new ProviderOption(ProviderKind.Antigravity, "Antigravity / Gemini")
        };
        ProviderCombo.ItemsSource = items;
        ProviderCombo.DisplayMemberPath = nameof(ProviderOption.Label);
        ProviderCombo.SelectedItem = items.First(p => p.Provider == _activeProvider);
        _suppressSelection = false;
    }

    private void SetupRangeCombo()
    {
        _suppressSelection = true;
        if (_activeProvider == ProviderKind.Antigravity)
        {
            var agOptions = new[]
            {
                new AgRangeOption(24, "Last 24 hours"),
                new AgRangeOption(24 * 7, "Last 7 days"),
                new AgRangeOption(24 * 28, "Last 28 days")
            };
            RangeCombo.ItemsSource = agOptions;
            RangeCombo.DisplayMemberPath = nameof(AgRangeOption.Label);
            RangeCombo.SelectedItem = agOptions.FirstOrDefault(o => o.Hours == _agRangeHours) ?? agOptions[1];
        }
        else
        {
            var options = Enum.GetValues<ModelRange>().Select(r => new RangeOption(r, r.Label())).ToList();
            RangeCombo.ItemsSource = options;
            RangeCombo.DisplayMemberPath = nameof(RangeOption.Label);
            RangeCombo.SelectedItem = options.FirstOrDefault(o => o.Range == _selectedRange) ?? options[0];
        }

        _suppressSelection = false;
    }

    private void OnProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection) return;
        if (ProviderCombo.SelectedItem is ProviderOption opt)
        {
            _activeProvider = opt.Provider;
            _viewModel.ActiveProviderTab = opt.Provider;
            SetupRangeCombo();
            RefreshDashboard();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BudgetViewModel.DailyActivity))
        {
            Dispatcher.BeginInvoke(RefreshDashboard);
        }
    }

    private void OnAntigravityPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is
            nameof(AntigravityViewModel.Snapshot) or
            nameof(AntigravityViewModel.History) or
            nameof(AntigravityViewModel.AvailableModels) or
            nameof(AntigravityViewModel.IsLoadingModels))
        {
            Dispatcher.BeginInvoke(RefreshDashboard);
        }
    }

    private void OnRangeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection) return;
        if (RangeCombo.SelectedItem is RangeOption opt)
        {
            _selectedRange = opt.Range;
            RefreshDashboard();
        }
        else if (RangeCombo.SelectedItem is AgRangeOption agOpt)
        {
            _agRangeHours = agOpt.Hours;
            RefreshDashboard();
        }
    }

    private void RefreshDashboard()
    {
        LiteLLMTabs.Visibility = _activeProvider == ProviderKind.LiteLLM ? Visibility.Visible : Visibility.Collapsed;
        AntigravityTabs.Visibility = _activeProvider == ProviderKind.Antigravity ? Visibility.Visible : Visibility.Collapsed;

        if (_activeProvider == ProviderKind.Antigravity)
        {
            RefreshAntigravityDashboard();
            return;
        }
        var now = DateTimeOffset.Now;
        var days = DashboardStats.Days(_viewModel.DailyActivity, _selectedRange, now, TimeZoneInfo.Local);
        var summary = DashboardStats.Summary(_viewModel.DailyActivity, _selectedRange, now, TimeZoneInfo.Local);
        _currentRows = DailyCostBreakdown.Rows(_viewModel.DailyActivity, _selectedRange, now, TimeZoneInfo.Local);

        RangeTotalText.Text = $"Total: {DashboardFormat.Dollars(DailyCostBreakdown.RangeTotal(_currentRows))}";

        if (days.Count == 0)
        {
            StatsEmptyText.Visibility = Visibility.Visible;
            StatsContentPanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            StatsEmptyText.Visibility = Visibility.Collapsed;
            StatsContentPanel.Visibility = Visibility.Visible;
            RenderKpis(summary);
            RenderTokensChart(days);
            RenderRequestsChart(days);
            RenderModelShare(days, summary.TotalSpend);
            RenderWeekdayChart(days);
        }

        RenderDailyCostRows(_currentRows);
    }

    private void RenderKpis(DashboardSummary summary)
    {
        KpiGrid.Children.Clear();
        AddKpiTile("Total spend", DashboardFormat.Dollars(summary.TotalSpend), null);
        AddKpiTile("Avg per active day", DashboardFormat.Dollars(summary.AvgPerActiveDay), $"{summary.ActiveDays} active days");
        AddKpiTile(
            "Most expensive day",
            summary.TopDay is not null ? DashboardFormat.Dollars(summary.TopDay.Spend) : "–",
            summary.TopDay is not null ? DashboardFormat.DisplayDate(summary.TopDay.Date) : null);
        AddKpiTile("Requests", summary.Requests.ToString("N0", CultureInfo.CurrentCulture), $"{summary.Failed:N0} failed");
        AddKpiTile("Failure rate", $"{summary.FailureRate.ToString("F1", CultureInfo.InvariantCulture)}%", null);
        AddKpiTile("Tokens", FormatCompact(summary.Tokens), $"P {FormatCompact(summary.Prompt)} • C {FormatCompact(summary.Completion)} • Cache {FormatCompact(summary.CacheRead)}");
        AddKpiTile(
            "Cost per 1K tokens",
            summary.CostPer1kTokens is not null ? $"${summary.CostPer1kTokens.Value.ToString("F4", CultureInfo.InvariantCulture)}" : "–",
            null);
        AddKpiTile("Top model", summary.TopModel ?? "–", null);
    }

    private void AddKpiTile(string title, string value, string? detail)
    {
        var border = new Border
        {
            Style = (Style)FindResource("CardBorderStyle"),
            Margin = new Thickness(4)
        };
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = title, FontSize = 11, Opacity = 0.7 });
        panel.Children.Add(new TextBlock
        {
            Text = value,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 0)
        });
        if (!string.IsNullOrEmpty(detail))
        {
            panel.Children.Add(new TextBlock
            {
                Text = detail,
                FontSize = 10.5,
                Opacity = 0.65,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            });
        }

        border.Child = panel;
        KpiGrid.Children.Add(border);
    }

    private void RenderTokensChart(IReadOnlyList<DailySpendData> days)
    {
        var ordered = days.OrderBy(d => d.Date, StringComparer.Ordinal).ToList();
        var labels = ordered.Select(d => d.Date.Length >= 10 ? d.Date[5..] : d.Date).ToArray();
        var axisPaint = new SolidColorPaint(new SKColor(150, 150, 150));

        TokensChart.Series =
        [
            new StackedColumnSeries<double>
            {
                Name = DailyTokenPoint.PromptKind,
                Values = ordered.Select(d => (double)d.Metrics.PromptTokens).ToArray(),
                Fill = new SolidColorPaint(new SKColor(59, 130, 246)),
                MaxBarWidth = 18
            },
            new StackedColumnSeries<double>
            {
                Name = DailyTokenPoint.CompletionKind,
                Values = ordered.Select(d => (double)d.Metrics.CompletionTokens).ToArray(),
                Fill = new SolidColorPaint(new SKColor(16, 185, 129)),
                MaxBarWidth = 18
            },
            new StackedColumnSeries<double>
            {
                Name = DailyTokenPoint.CacheReadKind,
                Values = ordered.Select(d => (double)d.Metrics.CacheReadInputTokens).ToArray(),
                Fill = new SolidColorPaint(new SKColor(245, 158, 11)),
                MaxBarWidth = 18
            }
        ];

        TokensChart.XAxes = [new Axis { Labels = labels, LabelsPaint = axisPaint, TextSize = 10 }];
        TokensChart.YAxes = [new Axis { LabelsPaint = axisPaint, TextSize = 10, MinLimit = 0, Labeler = v => FormatCompact((long)v) }];
    }

    private void RenderRequestsChart(IReadOnlyList<DailySpendData> days)
    {
        var points = DashboardStats.DailyRequests(days);
        var labels = points.Select(p => p.Date.Length >= 10 ? p.Date[5..] : p.Date).ToArray();
        var axisPaint = new SolidColorPaint(new SKColor(150, 150, 150));

        RequestsChart.Series =
        [
            new StackedColumnSeries<double>
            {
                Name = "Successful",
                Values = points.Select(p => (double)p.Ok).ToArray(),
                Fill = new SolidColorPaint(new SKColor(34, 197, 94)),
                MaxBarWidth = 18
            },
            new StackedColumnSeries<double>
            {
                Name = "Failed",
                Values = points.Select(p => (double)p.Failed).ToArray(),
                Fill = new SolidColorPaint(new SKColor(239, 68, 68)),
                MaxBarWidth = 18
            }
        ];

        RequestsChart.XAxes = [new Axis { Labels = labels, LabelsPaint = axisPaint, TextSize = 10 }];
        RequestsChart.YAxes = [new Axis { LabelsPaint = axisPaint, TextSize = 10, MinLimit = 0 }];
    }

    private void RenderModelShare(IReadOnlyList<DailySpendData> days, double totalSpend)
    {
        ModelSharePanel.Children.Clear();
        var parts = DashboardStats.ModelShare(days, top: 6);
        if (parts.Count == 0)
        {
            ModelSharePanel.Children.Add(new TextBlock { Text = "No per-model data for this range", Opacity = 0.65 });
            return;
        }

        var largest = parts.Max(p => p.Spend);
        var accentBrush = (System.Windows.Media.Brush)FindResource("AccentFillColorDefaultBrush");

        foreach (var part in parts)
        {
            var fraction = ModelSpendScale.Fraction(part.Spend, largest);
            var row = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            var topLine = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
            var rightText = new TextBlock
            {
                Text = $"{DashboardFormat.Dollars(part.Spend)} ({DashboardFormat.Share(part.Spend, totalSpend)})",
                FontSize = 12,
                Opacity = 0.75
            };
            DockPanel.SetDock(rightText, Dock.Right);
            topLine.Children.Add(rightText);
            topLine.Children.Add(new TextBlock { Text = part.Name, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
            row.Children.Add(topLine);

            var clampedFraction = Math.Clamp(fraction, 0.0, 1.0);
            var barGrid = new Grid { Height = 7 };
            barGrid.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(3.5),
                Background = new SolidColorBrush(MediaColor.FromArgb(40, 128, 128, 128))
            });
            if (clampedFraction > 0.001)
            {
                var fillGrid = new Grid();
                fillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(clampedFraction, GridUnitType.Star) });
                fillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0, 1.0 - clampedFraction), GridUnitType.Star) });

                var fillBar = new Border
                {
                    CornerRadius = new CornerRadius(3.5),
                    Background = accentBrush
                };
                Grid.SetColumn(fillBar, 0);
                fillGrid.Children.Add(fillBar);
                barGrid.Children.Add(fillGrid);
            }
            row.Children.Add(barGrid);
            ModelSharePanel.Children.Add(row);
        }
    }

    private void RenderWeekdayChart(IReadOnlyList<DailySpendData> days)
    {
        var weekdays = DashboardStats.WeekdaySpendTotals(days, TimeZoneInfo.Local);
        var maxVal = weekdays.Max(w => w.Spend);
        var axisPaint = new SolidColorPaint(new SKColor(150, 150, 150));

        WeekdayChart.Series =
        [
            new ColumnSeries<double>
            {
                Name = "Spend",
                Values = weekdays.Select(w => w.Spend).ToArray(),
                Fill = new SolidColorPaint(new SKColor(99, 102, 241)),
                MaxBarWidth = 28
            }
        ];
        WeekdayChart.XAxes = [new Axis { Labels = weekdays.Select(w => w.Label).ToArray(), LabelsPaint = axisPaint, TextSize = 11 }];
        WeekdayChart.YAxes =
        [
            new Axis
            {
                LabelsPaint = axisPaint,
                TextSize = 10,
                MinLimit = 0,
                Labeler = v => DashboardFormat.AxisDollars(v, maxVal)
            }
        ];
    }

    private void RenderDailyCostRows(IReadOnlyList<DailyCostRow> rows)
    {
        DailyCostsPanel.Children.Clear();
        if (rows.Count == 0)
        {
            DailyCostsPanel.Children.Add(new TextBlock
            {
                Text = "No daily spend data for this range",
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                Margin = new Thickness(0, 40, 0, 0),
                Opacity = 0.65
            });
            return;
        }

        foreach (var row in rows)
        {
            var card = new Border
            {
                Style = (Style)FindResource("CardBorderStyle"),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var stack = new StackPanel();
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var totalText = new TextBlock
            {
                Text = DashboardFormat.Dollars(row.Total),
                FontWeight = FontWeights.SemiBold,
                FontSize = 13
            };
            DockPanel.SetDock(totalText, Dock.Right);
            header.Children.Add(totalText);
            header.Children.Add(new TextBlock
            {
                Text = DashboardFormat.DisplayDate(row.Date),
                FontWeight = FontWeights.SemiBold,
                FontSize = 13
            });
            stack.Children.Add(header);

            foreach (var part in row.Parts)
            {
                var line = new DockPanel { Margin = new Thickness(8, 2, 0, 0) };
                var val = new TextBlock { Text = DashboardFormat.Dollars(part.Spend), FontSize = 12, Opacity = 0.8 };
                DockPanel.SetDock(val, Dock.Right);
                line.Children.Add(val);
                line.Children.Add(new TextBlock { Text = part.Name, FontSize = 12, Opacity = 0.8 });
                stack.Children.Add(line);
            }

            if (row.PartsExceedTotal)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "Model breakdown sum exceeds daily total",
                    FontSize = 11,
                    Foreground = new SolidColorBrush(MediaColor.FromRgb(249, 115, 22)),
                    Margin = new Thickness(8, 4, 0, 0)
                });
            }

            card.Child = stack;
            DailyCostsPanel.Children.Add(card);
        }
    }

    private void RefreshAntigravityDashboard()
    {
        var cutoff = DateTimeOffset.UtcNow.AddHours(-_agRangeHours);
        _currentAgEntries = _antigravityViewModel.History
            .Where(h => h.CapturedAtUtc >= cutoff)
            .OrderBy(h => h.CapturedAtUtc)
            .ToList();

        RangeTotalText.Text = $"{_currentAgEntries.Count.ToString(CultureInfo.InvariantCulture)} snapshots";

        if (_antigravityViewModel.AvailableModels.Count == 0 && !_antigravityViewModel.IsLoadingModels)
        {
            _ = _antigravityViewModel.LoadModelsAsync();
        }

        RenderAntigravityKpis();
        RenderAntigravityChart();
        RenderAntigravityModels();
    }

    private void RenderAntigravityKpis()
    {
        AgKpiGrid.Children.Clear();
        var snap = _antigravityViewModel.Snapshot;
        var now = DateTimeOffset.Now;
        var g5h = snap?.FindBucket(FloatingMetricKeys.Gemini5h);
        var gWk = snap?.FindBucket(FloatingMetricKeys.GeminiWeekly);

        AddAgKpiTile(
            "Gemini 5-Hour",
            g5h is not null ? g5h.FormatPercent(true) : "–",
            g5h?.FormatResetCountdown(now));
        AddAgKpiTile(
            "Gemini Weekly",
            gWk is not null ? gWk.FormatPercent(true) : "–",
            gWk?.FormatResetCountdown(now));

        var min5h = _currentAgEntries
            .Where(e => e.RemainingFractions.ContainsKey(FloatingMetricKeys.Gemini5h))
            .Select(e => e.RemainingFractions[FloatingMetricKeys.Gemini5h] * 100.0)
            .DefaultIfEmpty(-1)
            .Min();
        AddAgKpiTile(
            "Lowest 5h in range",
            min5h >= 0 ? $"{min5h.ToString("F0", CultureInfo.InvariantCulture)}%" : "–",
            $"{_currentAgEntries.Count} samples");

        AddAgKpiTile(
            "Active CLI Model",
            snap?.ActiveModel ?? "Default",
            null);
        AddAgKpiTile(
            "Quota Groups",
            (snap?.Groups.Count ?? 0).ToString(CultureInfo.InvariantCulture),
            $"{snap?.AllBuckets.Count ?? 0} buckets");
        AddAgKpiTile(
            "Model Variants",
            _antigravityViewModel.AvailableModels.Count > 0
                ? _antigravityViewModel.AvailableModels.Count.ToString(CultureInfo.InvariantCulture)
                : "–",
            "via `agy models`");
    }

    private void AddAgKpiTile(string title, string value, string? detail)
    {
        var border = new Border
        {
            Style = (Style)FindResource("CardBorderStyle"),
            Margin = new Thickness(4)
        };
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = title, FontSize = 11, Opacity = 0.7 });
        panel.Children.Add(new TextBlock
        {
            Text = value,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 3, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (!string.IsNullOrEmpty(detail))
        {
            panel.Children.Add(new TextBlock
            {
                Text = detail,
                FontSize = 10.5,
                Opacity = 0.65,
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        border.Child = panel;
        AgKpiGrid.Children.Add(border);
    }

    private void RenderAntigravityChart()
    {
        if (_currentAgEntries.Count < 2)
        {
            AgChartEmptyText.Visibility = Visibility.Visible;
            AgHistoryChart.Visibility = Visibility.Collapsed;
            return;
        }

        AgChartEmptyText.Visibility = Visibility.Collapsed;
        AgHistoryChart.Visibility = Visibility.Visible;

        var g5h = new List<DateTimePoint>();
        var gWk = new List<DateTimePoint>();
        var tp5h = new List<DateTimePoint>();
        foreach (var entry in _currentAgEntries)
        {
            var localDt = entry.CapturedAtUtc.ToLocalTime().DateTime;
            if (entry.RemainingFractions.TryGetValue(FloatingMetricKeys.Gemini5h, out var v5))
                g5h.Add(new DateTimePoint(localDt, Math.Round(v5 * 100.0, 1)));
            if (entry.RemainingFractions.TryGetValue(FloatingMetricKeys.GeminiWeekly, out var vw))
                gWk.Add(new DateTimePoint(localDt, Math.Round(vw * 100.0, 1)));
            if (entry.RemainingFractions.TryGetValue(FloatingMetricKeys.ThirdParty5h, out var v3) && v3 < 0.999)
                tp5h.Add(new DateTimePoint(localDt, Math.Round(v3 * 100.0, 1)));
        }

        var series = new List<ISeries>();
        if (g5h.Count >= 2)
        {
            series.Add(new LineSeries<DateTimePoint>
            {
                Name = "Gemini 5h",
                Values = g5h,
                Fill = null,
                GeometrySize = 4,
                Stroke = new SolidColorPaint(new SKColor(34, 197, 94), 2)
            });
        }

        if (gWk.Count >= 2)
        {
            series.Add(new LineSeries<DateTimePoint>
            {
                Name = "Gemini Weekly",
                Values = gWk,
                Fill = null,
                GeometrySize = 4,
                Stroke = new SolidColorPaint(new SKColor(139, 92, 246), 2)
            });
        }

        if (tp5h.Count >= 2)
        {
            series.Add(new LineSeries<DateTimePoint>
            {
                Name = "Claude/GPT 5h",
                Values = tp5h,
                Fill = null,
                GeometrySize = 4,
                Stroke = new SolidColorPaint(new SKColor(249, 115, 22), 2)
            });
        }

        var isDark = ThemeHelper.IsDarkAppTheme(this);
        var labelPaint = new SolidColorPaint(isDark ? new SKColor(180, 185, 195) : new SKColor(90, 95, 105));
        var unit = _agRangeHours <= 24 ? TimeSpan.FromHours(3) : TimeSpan.FromDays(1);
        var fmt = _agRangeHours <= 24 ? "HH:mm" : "MMM d";

        AgHistoryChart.Series = series;
        AgHistoryChart.XAxes = [new DateTimeAxis(unit, d => d.ToString(fmt, CultureInfo.InvariantCulture)) { TextSize = 10, LabelsPaint = labelPaint }];
        AgHistoryChart.YAxes = [new Axis { MinLimit = 0, MaxLimit = 100, TextSize = 10, Labeler = v => $"{v:F0}%", LabelsPaint = labelPaint }];
    }

    private void RenderAntigravityModels()
    {
        AgModelsPanel.Children.Clear();
        if (_antigravityViewModel.IsLoadingModels)
        {
            AgModelsPanel.Children.Add(new TextBlock { Text = "Loading model variants from `agy models`...", Opacity = 0.7 });
            return;
        }

        if (!string.IsNullOrWhiteSpace(_antigravityViewModel.ModelsError))
        {
            AgModelsPanel.Children.Add(new TextBlock
            {
                Text = _antigravityViewModel.ModelsError,
                Foreground = new SolidColorBrush(MediaColor.FromRgb(239, 68, 68))
            });
            return;
        }

        var grouped = _antigravityViewModel.AvailableModels
            .GroupBy(m => m.Family, StringComparer.OrdinalIgnoreCase);

        foreach (var grp in grouped)
        {
            var card = new Border
            {
                Style = (Style)FindResource("CardBorderStyle"),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock
            {
                Text = grp.Key,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                Margin = new Thickness(0, 0, 0, 4)
            });
            foreach (var v in grp)
            {
                var row = new DockPanel { Margin = new Thickness(8, 1, 0, 1) };
                var idText = new TextBlock
                {
                    Text = v.Id,
                    FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas, Segoe UI"),
                    FontSize = 11.5,
                    Opacity = 0.65
                };
                DockPanel.SetDock(idText, Dock.Right);
                row.Children.Add(idText);
                row.Children.Add(new TextBlock
                {
                    Text = v.EffortLevel is not null ? $"Effort: {v.EffortLevel}" : v.DisplayName,
                    FontSize = 12
                });
                sp.Children.Add(row);
            }

            card.Child = sp;
            AgModelsPanel.Children.Add(card);
        }
    }

    private void OnRefreshAgModelsClick(object sender, RoutedEventArgs e) =>
        _ = _antigravityViewModel.LoadModelsAsync();

    private void OnExportCsvClick(object sender, RoutedEventArgs e)
    {
        var today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string csv;
        string defaultName;
        if (_activeProvider == ProviderKind.Antigravity)
        {
            csv = AntigravityCsv.Export(_currentAgEntries);
            defaultName = $"antigravity-quota-{_agRangeHours}h-{today}.csv";
        }
        else
        {
            csv = DailyCostCsv.Text(_currentRows);
            defaultName = $"daily-costs-{_selectedRange.ToStorageValue()}-{today}.csv";
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
            FileName = defaultName,
            DefaultExt = ".csv"
        };

        if (dialog.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, ex.Message, "Export Failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string FormatCompact(long value) => value switch
    {
        >= 1_000_000_000 => $"{(value / 1_000_000_000.0).ToString("F1", CultureInfo.InvariantCulture)}B",
        >= 1_000_000 => $"{(value / 1_000_000.0).ToString("F1", CultureInfo.InvariantCulture)}M",
        >= 1_000 => $"{(value / 1_000.0).ToString("F1", CultureInfo.InvariantCulture)}K",
        _ => value.ToString(CultureInfo.InvariantCulture)
    };

    private sealed record RangeOption(ModelRange Range, string Label);
    private sealed record AgRangeOption(int Hours, string Label);
    private sealed record ProviderOption(ProviderKind Provider, string Label);
}
