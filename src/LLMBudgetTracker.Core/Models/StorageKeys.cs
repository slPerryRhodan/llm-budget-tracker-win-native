using LLMBudgetTracker.Core.Services;

namespace LLMBudgetTracker.Core.Models;

public static class StorageKeys
{
    public static class App
    {
        public const string EndpointUrl = "endpointURL";
        public const string UpdateIntervalMinutes = "updateIntervalMinutes";
        public const string DisplayMode = "displayMode";
        public const string IconStyle = "iconStyle";
        public const string TrayIconStyle = "trayIconStyle";
        public const string FloatingWidgetEnabled = "floatingWidgetEnabled";
        public const string FloatingWidgetLeft = "floatingWidget.left";
        public const string FloatingWidgetTop = "floatingWidget.top";
        public const string DailyActivityEnabled = "dailyActivityEnabled";
        public const string DailyActivityCache = "dailyActivity.cache";
        public const string ShowRemaining = "showRemaining";
        public const string LinePosition = "menuBarLinePosition";
    }

    public static class Dashboard
    {
        public const string AutosaveName = "Dashboard";
        public const string FrameKey = "WindowFrame." + AutosaveName;
    }

    public static class DevMode
    {
        public const string IsEnabled = "devMode.isEnabled";
        public const string Spend = "devMode.spend";
        public const string HasMaxBudget = "devMode.hasMaxBudget";
        public const string MaxBudget = "devMode.maxBudget";
        public const string HasReset = "devMode.hasReset";
        public const string DaysRemaining = "devMode.daysRemaining";
        public const string TotalDays = "devMode.totalDays";
        public const string Unlocked = "devMode.unlocked";
    }

    public static class DevLog
    {
        public const string Requests = "devLog.requests";
    }

    public static class ChartUi
    {
        public const string UnifiedChartMetric = "ui.unifiedChart.metric";
        public const string UnifiedChartModel = "ui.unifiedChart.model";
        public const string ModelSpendRange = "ui.modelSpend.range";
    }

    public static class Update
    {
        public const string LastCheck = "update.lastCheck";
        public const string LatestVersion = "update.latestVersion";
        public const string LatestPublishedAt = "update.latestPublishedAt";
        public const string DismissedVersion = "update.dismissedVersion";
        public const string CheckEnabled = "update.checkEnabled";
    }

    public static readonly IReadOnlyList<string> AllKeys =
    [
        App.EndpointUrl, App.UpdateIntervalMinutes, App.DisplayMode, App.IconStyle,
        App.TrayIconStyle, App.FloatingWidgetEnabled, App.FloatingWidgetLeft, App.FloatingWidgetTop,
        App.DailyActivityEnabled, App.DailyActivityCache, App.ShowRemaining, App.LinePosition,
        DevMode.IsEnabled, DevMode.Spend, DevMode.HasMaxBudget, DevMode.MaxBudget,
        DevMode.HasReset, DevMode.DaysRemaining, DevMode.TotalDays, DevMode.Unlocked,
        DevLog.Requests, Dashboard.FrameKey,
        ChartUi.UnifiedChartMetric, ChartUi.UnifiedChartModel, ChartUi.ModelSpendRange,
        Update.LastCheck, Update.LatestVersion, Update.LatestPublishedAt, Update.DismissedVersion,
        Update.CheckEnabled
    ];

    public static bool LoadShowRemaining(ISettingsStore store) =>
        store.GetBool(App.ShowRemaining) ?? false;

    public static void SaveShowRemaining(bool value, ISettingsStore store) =>
        store.SetBool(App.ShowRemaining, value);
}
