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
        public const string FloatingWidgetTopmost = "floatingWidget.topmost";
        public const string FloatingWidgetLeft = "floatingWidget.left";
        public const string FloatingWidgetTop = "floatingWidget.top";
        public const string FloatingWidgetWidth = "floatingWidget.width";
        public const string FloatingWidgetHeight = "floatingWidget.height";
        public const string FloatingWidgetOpacity = "floatingWidget.opacity";
        public const string FloatingWidgetDockedToTaskbar = "floatingWidget.dockedToTaskbar";
        public const string FloatingWidgetTaskbarLocked = "floatingWidget.taskbarLocked";
        public const string FloatingWidgetTaskbarLayout = "floatingWidget.taskbarLayout";
        public const string FloatingWidgetDockedStyle = "floatingWidget.dockedStyle";
        public const string FloatingWidgetTaskbarOffsetX = "floatingWidget.taskbarOffsetX";
        public const string FloatingWidgetTaskbarMonitor = "floatingWidget.taskbarMonitor";
        public const string FloatingWidgetDockedWidth = "floatingWidget.dockedWidth";
        public const string HideSystemTrayIcons = "ui.hideSystemTrayIcons";
        public const string DailyActivityEnabled = "dailyActivityEnabled";
        public const string DailyActivityCache = "dailyActivity.cache";
        public const string ShowRemaining = "showRemaining";
        public const string LinePosition = "menuBarLinePosition";
        public const string LiteLLMEnabled = "providers.litellm.enabled";
        public const string ActiveProviderTab = "ui.activeProviderTab";
        public const string FloatingWidgetMetrics = "floatingWidget.metrics";
    }

    public static class Antigravity
    {
        public const string Enabled = "providers.antigravity.enabled";
        public const string CliPath = "providers.antigravity.cliPath";
        public const string TrayMode = "providers.antigravity.trayMode";
        public const string PinnedBucketId = "providers.antigravity.pinnedBucketId";
        public const string ExtraTrayBuckets = "providers.antigravity.extraTrayBuckets";
        public const string SnapshotsCache = "providers.antigravity.snapshotsCache";
        public const string NotificationsEnabled = "providers.antigravity.notificationsEnabled";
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
        public const string AgGemini5hRemainingPct = "devMode.ag.gemini5hRemainingPct";
        public const string AgGeminiWeeklyRemainingPct = "devMode.ag.geminiWeeklyRemainingPct";
        public const string AgThirdParty5hRemainingPct = "devMode.ag.3p5hRemainingPct";
        public const string AgThirdPartyWeeklyRemainingPct = "devMode.ag.3pWeeklyRemainingPct";
        public const string AgGemini5hResetHours = "devMode.ag.gemini5hResetHours";
        public const string AgGeminiWeeklyResetDays = "devMode.ag.geminiWeeklyResetDays";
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
        public const string LatestReleasePageUrl = "update.latestReleasePageUrl";
        public const string LatestInstallerAssetName = "update.latestInstallerAssetName";
        public const string LatestInstallerDownloadUrl = "update.latestInstallerDownloadUrl";
        public const string LatestChecksumsDownloadUrl = "update.latestChecksumsDownloadUrl";
        public const string DismissedVersion = "update.dismissedVersion";
        public const string CheckEnabled = "update.checkEnabled";
    }

    public static readonly IReadOnlyList<string> AllKeys =
    [
        App.EndpointUrl, App.UpdateIntervalMinutes, App.DisplayMode, App.IconStyle,
        App.TrayIconStyle, App.FloatingWidgetEnabled, App.FloatingWidgetTopmost,
        App.FloatingWidgetLeft, App.FloatingWidgetTop, App.FloatingWidgetWidth,
        App.FloatingWidgetHeight, App.FloatingWidgetOpacity,
        App.FloatingWidgetDockedToTaskbar, App.FloatingWidgetTaskbarLocked,
        App.FloatingWidgetTaskbarLayout, App.FloatingWidgetDockedStyle,
        App.FloatingWidgetTaskbarOffsetX, App.FloatingWidgetTaskbarMonitor,
        App.FloatingWidgetDockedWidth, App.HideSystemTrayIcons,
        App.DailyActivityEnabled, App.DailyActivityCache, App.ShowRemaining, App.LinePosition,
        App.LiteLLMEnabled, App.ActiveProviderTab, App.FloatingWidgetMetrics,
        Antigravity.Enabled, Antigravity.CliPath, Antigravity.TrayMode,
        Antigravity.PinnedBucketId, Antigravity.ExtraTrayBuckets, Antigravity.SnapshotsCache,
        Antigravity.NotificationsEnabled,
        DevMode.IsEnabled, DevMode.Spend, DevMode.HasMaxBudget, DevMode.MaxBudget,
        DevMode.HasReset, DevMode.DaysRemaining, DevMode.TotalDays, DevMode.Unlocked,
        DevMode.AgGemini5hRemainingPct, DevMode.AgGeminiWeeklyRemainingPct,
        DevMode.AgThirdParty5hRemainingPct, DevMode.AgThirdPartyWeeklyRemainingPct,
        DevMode.AgGemini5hResetHours, DevMode.AgGeminiWeeklyResetDays,
        DevLog.Requests, Dashboard.FrameKey,
        ChartUi.UnifiedChartMetric, ChartUi.UnifiedChartModel, ChartUi.ModelSpendRange,
        Update.LastCheck, Update.LatestVersion, Update.LatestPublishedAt,
        Update.LatestReleasePageUrl, Update.LatestInstallerAssetName,
        Update.LatestInstallerDownloadUrl, Update.LatestChecksumsDownloadUrl,
        Update.DismissedVersion, Update.CheckEnabled
    ];

    public static bool LoadShowRemaining(ISettingsStore store) =>
        store.GetBool(App.ShowRemaining) ?? false;

    public static void SaveShowRemaining(bool value, ISettingsStore store) =>
        store.SetBool(App.ShowRemaining, value);
}
