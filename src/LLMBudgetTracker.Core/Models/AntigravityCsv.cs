using System.Globalization;

namespace LLMBudgetTracker.Core.Models;

/// <summary>
/// Exports encrypted Antigravity quota snapshot history to culture-invariant CSV
/// with spreadsheet formula-injection neutralization.
/// </summary>
public static class AntigravityCsv
{
    private static readonly char[] CsvSpecialChars = [',', '"', '\r', '\n'];
    private static readonly char[] FormulaPrefixes = ['=', '+', '-', '@', '\t', '\r'];

    public static string Export(IEnumerable<AntigravityHistoryEntry> entries)
    {
        var lines = new List<string> { "timestamp_utc,bucket_id,remaining_percent,used_percent,reset_time_utc" };

        foreach (var entry in entries.OrderBy(e => e.CapturedAtUtc))
        {
            var ts = Escaped(entry.CapturedAtUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
            foreach (var (bucketId, remaining) in entry.RemainingFractions.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                var clamped = Math.Clamp(remaining, 0.0, 1.0);
                var remPct = (clamped * 100.0).ToString("F2", CultureInfo.InvariantCulture);
                var usedPct = ((1.0 - clamped) * 100.0).ToString("F2", CultureInfo.InvariantCulture);
                entry.ResetTimesUtc.TryGetValue(bucketId, out var reset);
                var resetStr = reset is not null
                    ? Escaped(reset.Value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture))
                    : "";

                lines.Add($"{ts},{SafeTextField(bucketId)},{remPct},{usedPct},{resetStr}");
            }
        }

        return string.Join("\r\n", lines) + "\r\n";
    }

    private static string SafeTextField(string value)
    {
        var needsPrefix = value.Length > 0 && Array.IndexOf(FormulaPrefixes, value[0]) >= 0;
        return Escaped(needsPrefix ? "'" + value : value);
    }

    private static string Escaped(string value)
    {
        if (value.IndexOfAny(CsvSpecialChars) < 0)
        {
            return value;
        }

        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}
