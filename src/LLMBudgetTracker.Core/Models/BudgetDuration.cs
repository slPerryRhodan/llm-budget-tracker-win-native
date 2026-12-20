using System.Globalization;

namespace LLMBudgetTracker.Core.Models;

public static class BudgetDuration
{
    /// <summary>
    /// Parses a LiteLLM budget_duration ("30s", "24h", "30d", "1w", "1mo") into a whole number of days.
    /// Returns null for indefinite periods so callers can avoid open-ended loops.
    /// </summary>
    public static int? Days(string duration)
    {
        var s = duration.ToLowerInvariant();
        if (s.Contains("indefinite", StringComparison.Ordinal) || s is "none" or "never")
        {
            return null;
        }

        if (s == "daily") return 1;
        if (s == "weekly") return 7;
        if (s == "monthly") return 30;

        if (s.EndsWith("mo", StringComparison.Ordinal) &&
            int.TryParse(s[..^2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var months))
        {
            return Math.Max(1, months * 30);
        }

        if (s.EndsWith('w') &&
            int.TryParse(s[..^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var weeks))
        {
            return Math.Max(1, weeks * 7);
        }

        if (s.EndsWith('d') &&
            int.TryParse(s[..^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var days))
        {
            return Math.Max(days, 1);
        }

        if (s.EndsWith('s') &&
            int.TryParse(s[..^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
        {
            return Math.Max(1, (int)Math.Ceiling(seconds / 86_400.0));
        }

        if (s.EndsWith('h') &&
            int.TryParse(s[..^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours))
        {
            return Math.Max(1, (int)Math.Ceiling(hours / 24.0));
        }

        if (s.EndsWith('m') &&
            int.TryParse(s[..^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes))
        {
            return Math.Max(1, (int)Math.Ceiling(minutes / 1_440.0));
        }

        return 30;
    }
}
