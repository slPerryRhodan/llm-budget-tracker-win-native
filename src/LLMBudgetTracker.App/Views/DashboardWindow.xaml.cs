using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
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
using Microsoft.Win32;
using SkiaSharp;
using MediaColor = System.Windows.Media.Color;

namespace LLMBudgetTracker.App.Views;

public partial class DashboardWindow : Window
{
    private readonly BudgetViewModel _viewModel;
    private ModelRange _selectedRange = ModelRange.ThisMonth;
    private IReadOnlyList<DailyCostRow> _currentRows = [];

    public DashboardWindow(BudgetViewModel viewModel, ISettingsStore settings)
    {
        InitializeComponent();
        _viewModel = viewModel;
        WindowBoundsPersistence.ConfigureDashboardWindow(this, settings);

        var options = Enum.GetValues<ModelRange>().Select(r => new RangeOption(r, r.Label())).ToList();
        RangeCombo.ItemsSource = options;
        RangeCombo.DisplayMemberPath = nameof(RangeOption.Label);
        RangeCombo.SelectedItem = options[0];

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Closed += (_, _) => _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        RefreshDashboard();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BudgetViewModel.DailyActivity))
        {
            Dispatcher.BeginInvoke(RefreshDashboard);
        }
    }

    private void OnRangeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RangeCombo.SelectedItem is RangeOption opt)
        {
            _selectedRange = opt.Range;
            RefreshDashboard();
        }
    }

    private void RefreshDashboard()
    {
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

            var barGrid = new Grid { Height = 7 };
            barGrid.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(3.5),
                Background = new SolidColorBrush(MediaColor.FromArgb(40, 128, 128, 128))
            });
            barGrid.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(3.5),
                Background = accentBrush,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                Width = 620 * fraction
            });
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

    private void OnExportCsvClick(object sender, RoutedEventArgs e)
    {
        var csv = DailyCostCsv.Text(_currentRows);
        var today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
            FileName = $"daily-costs-{_selectedRange.ToStorageValue()}-{today}.csv",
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
}
