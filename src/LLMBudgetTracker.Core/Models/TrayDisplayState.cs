using System.Globalization;

namespace LLMBudgetTracker.Core.Models;

/// <summary>
/// Computed visual state for the Windows system tray icon, driven by the same
/// DisplayMode and ShowRemaining settings as the floating progress bar widget.
/// </summary>
public sealed record TrayDisplayState(
    string CompactText,
    double Progress,
    PacingStatus PacingStatus,
    bool IsError,
    bool HasProgress)
{
    public static TrayDisplayState Build(
        AppLoadState appState,
        BudgetInfo? budgetInfo,
        MenuBarDisplayMode displayMode,
        bool showRemaining,
        PacingStatus pacingStatus)
    {
        switch (appState)
        {
            case AppLoadState.NotConfigured:
                return new TrayDisplayState("--", 0.0, PacingStatus.Unknown, IsError: false, HasProgress: false);

            case AppLoadState.Loading when budgetInfo is null:
            case AppLoadState.Offline when budgetInfo is null:
                return new TrayDisplayState("...", 0.0, PacingStatus.Unknown, IsError: false, HasProgress: false);

            case AppLoadState.AuthError:
            case AppLoadState.NetworkError:
            case AppLoadState.InvalidData:
            case AppLoadState.UnknownError:
                return new TrayDisplayState("!", 0.0, PacingStatus.Unknown, IsError: true, HasProgress: false);

            case AppLoadState.RateLimited when budgetInfo is null:
                return new TrayDisplayState("!", 0.0, PacingStatus.Unknown, IsError: true, HasProgress: false);
        }

        if (budgetInfo is null)
        {
            return new TrayDisplayState("--", 0.0, PacingStatus.Unknown, IsError: false, HasProgress: false);
        }

        var text = FormatCompactValue(budgetInfo, displayMode, showRemaining);
        var hasProgress = budgetInfo.HasBudgetLimit && budgetInfo.MaxBudget is > 0;
        var progress = hasProgress ? Math.Clamp(budgetInfo.FillFraction(showRemaining), 0.0, 1.0) : 0.0;

        return new TrayDisplayState(text, progress, pacingStatus, IsError: false, HasProgress: hasProgress);
    }

    public static string FormatCompactValue(
        BudgetInfo info,
        MenuBarDisplayMode displayMode,
        bool showRemaining)
    {
        if (displayMode == MenuBarDisplayMode.Percentage && info.MaxBudget is > 0)
        {
            var share = showRemaining
                ? info.RemainingBudget / info.MaxBudget.Value
                : info.Spend / info.MaxBudget.Value;
            var pct = (int)Math.Round(Math.Max(0.0, share) * 100.0, MidpointRounding.AwayFromZero);
            if (pct > 100) return "99+";
            if (pct == 100) return "100";
            return $"{pct.ToString(CultureInfo.InvariantCulture)}%";
        }

        var value = info.ShowsRemaining(showRemaining) ? info.RemainingBudget : info.Spend;
        return FormatCompactAmount(value);
    }

    public static string FormatCompactAmount(double amount)
    {
        var safe = Math.Max(0.0, amount);
        if (safe < 99.5)
        {
            var rounded = (int)Math.Round(safe, MidpointRounding.AwayFromZero);
            return $"${rounded.ToString(CultureInfo.InvariantCulture)}";
        }

        if (safe < 999.5)
        {
            var rounded = (int)Math.Round(safe, MidpointRounding.AwayFromZero);
            return rounded.ToString(CultureInfo.InvariantCulture);
        }

        if (safe < 999_500.0)
        {
            var thousands = safe / 1000.0;
            if (thousands < 9.95)
            {
                var roundedTenths = Math.Round(thousands, 1, MidpointRounding.AwayFromZero);
                return $"{roundedTenths.ToString("0.#", CultureInfo.InvariantCulture)}k";
            }

            var roundedK = (int)Math.Round(thousands, MidpointRounding.AwayFromZero);
            return $"{roundedK.ToString(CultureInfo.InvariantCulture)}k";
        }

        var millions = safe / 1_000_000.0;
        var roundedM = Math.Round(millions, 1, MidpointRounding.AwayFromZero);
        return $"{roundedM.ToString("0.#", CultureInfo.InvariantCulture)}M";
    }
}
