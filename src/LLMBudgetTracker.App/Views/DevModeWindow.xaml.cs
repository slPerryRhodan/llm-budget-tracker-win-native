using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;
using LLMBudgetTracker.Core.ViewModels;

namespace LLMBudgetTracker.App.Views;

public partial class DevModeWindow : Window
{
    private readonly BudgetViewModel _viewModel;
    private readonly AntigravityViewModel _antigravityViewModel;
    private readonly IClipboardService _clipboard;
    private ApiRequestLog? _selectedLog;

    public DevModeWindow(
        BudgetViewModel viewModel,
        AntigravityViewModel antigravityViewModel,
        IClipboardService clipboard)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _antigravityViewModel = antigravityViewModel;
        _clipboard = clipboard;

        LoadFields();
        RefreshLogList();
    }

    private void LoadFields()
    {
        var dev = _viewModel.DevMode;
        OverrideToggle.IsChecked = dev.IsEnabled;
        SpendBox.Text = dev.Spend.ToString("F2", CultureInfo.InvariantCulture);
        HasMaxBudgetCheck.IsChecked = dev.HasMaxBudget;
        MaxBudgetBox.Text = dev.MaxBudget.ToString("F2", CultureInfo.InvariantCulture);
        MaxBudgetBox.IsEnabled = dev.HasMaxBudget;
        HasResetCheck.IsChecked = dev.HasReset;
        DaysRemainingBox.Text = dev.DaysRemaining.ToString(CultureInfo.InvariantCulture);
        TotalDaysBox.Text = dev.TotalDays.ToString(CultureInfo.InvariantCulture);
        DaysRemainingBox.IsEnabled = dev.HasReset;
        TotalDaysBox.IsEnabled = dev.HasReset;

        AgGemini5hBox.Text = dev.AgGemini5hRemainingPct.ToString("F0", CultureInfo.InvariantCulture);
        AgGeminiWeeklyBox.Text = dev.AgGeminiWeeklyRemainingPct.ToString("F0", CultureInfo.InvariantCulture);
        Ag3p5hBox.Text = dev.AgThirdParty5hRemainingPct.ToString("F0", CultureInfo.InvariantCulture);
        Ag3pWeeklyBox.Text = dev.AgThirdPartyWeeklyRemainingPct.ToString("F0", CultureInfo.InvariantCulture);
        Ag5hResetBox.Text = dev.AgGemini5hResetHours.ToString("F1", CultureInfo.InvariantCulture);
        AgWeeklyResetBox.Text = dev.AgGeminiWeeklyResetDays.ToString("F1", CultureInfo.InvariantCulture);
    }

    private void OnDevValueChanged(object sender, RoutedEventArgs e)
    {
        MaxBudgetBox.IsEnabled = HasMaxBudgetCheck.IsChecked == true;
        DaysRemainingBox.IsEnabled = HasResetCheck.IsChecked == true;
        TotalDaysBox.IsEnabled = HasResetCheck.IsChecked == true;
    }

    private void OnApplyClick(object sender, RoutedEventArgs e)
    {
        var dev = _viewModel.DevMode;
        var wasEnabled = dev.IsEnabled;
        dev.IsEnabled = OverrideToggle.IsChecked == true;

        if (double.TryParse(SpendBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var spend))
        {
            dev.Spend = Math.Max(0, spend);
        }

        dev.HasMaxBudget = HasMaxBudgetCheck.IsChecked == true;
        if (double.TryParse(MaxBudgetBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var maxBudget))
        {
            dev.MaxBudget = Math.Max(0, maxBudget);
        }

        dev.HasReset = HasResetCheck.IsChecked == true;
        if (int.TryParse(DaysRemainingBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var daysRem))
        {
            dev.DaysRemaining = Math.Max(0, daysRem);
        }

        if (int.TryParse(TotalDaysBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var totalDays))
        {
            dev.TotalDays = Math.Max(1, totalDays);
        }

        if (double.TryParse(AgGemini5hBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var ag5h))
        {
            dev.AgGemini5hRemainingPct = ag5h;
        }

        if (double.TryParse(AgGeminiWeeklyBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var agWk))
        {
            dev.AgGeminiWeeklyRemainingPct = agWk;
        }

        if (double.TryParse(Ag3p5hBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var ag3p5h))
        {
            dev.AgThirdParty5hRemainingPct = ag3p5h;
        }

        if (double.TryParse(Ag3pWeeklyBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var ag3pWk))
        {
            dev.AgThirdPartyWeeklyRemainingPct = ag3pWk;
        }

        if (double.TryParse(Ag5hResetBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var ag5hReset))
        {
            dev.AgGemini5hResetHours = ag5hReset;
        }

        if (double.TryParse(AgWeeklyResetBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var agWkReset))
        {
            dev.AgGeminiWeeklyResetDays = agWkReset;
        }

        if (wasEnabled != dev.IsEnabled)
        {
            _viewModel.ClearDailyActivityData();
        }

        _ = _viewModel.RefreshAllAsync();
    }

    private void RefreshLogList()
    {
        var items = _viewModel.RequestLogger.GetSnapshot()
            .Select(log => new LogListItem(
                log,
                $"{log.Timestamp.ToLocalTime():HH:mm:ss}  [{(log.StatusCode?.ToString(CultureInfo.InvariantCulture) ?? "ERR")}] {log.Endpoint}"))
            .ToList();
        LogListBox.ItemsSource = items;
        LogListBox.DisplayMemberPath = nameof(LogListItem.Label);
        if (items.Count > 0)
        {
            LogListBox.SelectedIndex = 0;
        }
        else
        {
            LogDetailBox.Text = "No API requests recorded yet.";
        }
    }

    private void OnLogSelected(object sender, SelectionChangedEventArgs e)
    {
        if (LogListBox.SelectedItem is not LogListItem item)
        {
            _selectedLog = null;
            return;
        }

        _selectedLog = item.Log;
        var sb = new StringBuilder();
        sb.AppendLine($"{item.Log.RequestMethod ?? "GET"} {item.Log.RequestUrl}");
        sb.AppendLine($"Time:   {item.Log.Timestamp.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Status: {(item.Log.StatusCode?.ToString() ?? "n/a")}");
        if (!string.IsNullOrEmpty(item.Log.ErrorMessage))
        {
            sb.AppendLine($"Error:  {item.Log.ErrorMessage}");
        }

        if (item.Log.ExtractedFields.Count > 0)
        {
            sb.AppendLine("\n--- Extracted Fields ---");
            foreach (var field in item.Log.ExtractedFields)
            {
                sb.AppendLine($"{field.Name}: {field.Value}");
            }
        }

        if (!string.IsNullOrEmpty(item.Log.ResponseBody))
        {
            sb.AppendLine("\n--- Sanitized Response ---");
            sb.AppendLine(ResponseSanitizer.TruncatedForDisplay(item.Log.ResponseBody));
        }

        LogDetailBox.Text = sb.ToString();
    }

    private async void OnCopyBodyClick(object sender, RoutedEventArgs e)
    {
        if (_selectedLog is null) return;
        _clipboard.SetText(_selectedLog.ResponseBody);
        CopyBodyButton.Content = "Copied!";
        await Task.Delay(1500);
        CopyBodyButton.Content = "Copy Body";
    }

    private void OnClearLogsClick(object sender, RoutedEventArgs e)
    {
        _viewModel.RequestLogger.Clear();
        RefreshLogList();
    }

    private sealed record LogListItem(ApiRequestLog Log, string Label);
}
