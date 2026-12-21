using System.Globalization;
using LLMBudgetTracker.Core.Models;

namespace LLMBudgetTracker.Core.Services;

public sealed record QuotaAlert(
    string BucketId,
    string Title,
    string Message,
    bool IsWarning);

/// <summary>
/// Evaluates Antigravity quota transitions and emits deduplicated low-quota (20% / 5%)
/// and quota-reset notifications (at most once per threshold per reset cycle).
/// </summary>
public sealed class AntigravityNotificationEvaluator
{
    private const double WarningThresholdPercent = 20.0;
    private const double CriticalThresholdPercent = 5.0;

    private readonly Dictionary<string, BucketTrackState> _previous = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _sentTokens = new(StringComparer.Ordinal);

    private sealed record BucketTrackState(double RemainingPercent, DateTimeOffset? ResetTime);

    public IReadOnlyList<QuotaAlert> Evaluate(AntigravityUsageSnapshot snapshot, bool notificationsEnabled)
    {
        var alerts = new List<QuotaAlert>();

        foreach (var group in snapshot.Groups)
        {
            foreach (var bucket in group.Buckets)
            {
                var remPct = bucket.RemainingPercent;
                var cycleKey = bucket.ResetTime?.ToUniversalTime().ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture) ?? "none";

                if (_previous.TryGetValue(bucket.Id, out var prev))
                {
                    var resetOccurred =
                        prev.RemainingPercent < 95.0 &&
                        (
                            (bucket.ResetTime is not null && prev.ResetTime is not null &&
                             bucket.ResetTime.Value > prev.ResetTime.Value.AddMinutes(5)) ||
                            (remPct >= 99.0 && prev.RemainingPercent <= 90.0)
                        );

                    if (resetOccurred && notificationsEnabled)
                    {
                        var resetToken = $"reset:{bucket.Id}:{cycleKey}";
                        if (_sentTokens.Add(resetToken))
                        {
                            alerts.Add(new QuotaAlert(
                                BucketId: bucket.Id,
                                Title: "Antigravity Quota Reset",
                                Message: $"{group.Name} ({bucket.ShortWindowLabel}) has refreshed to {remPct.ToString("F0", CultureInfo.InvariantCulture)}%.",
                                IsWarning: false));
                        }
                    }
                }

                if (notificationsEnabled && !bucket.IsUnused)
                {
                    if (remPct <= CriticalThresholdPercent)
                    {
                        var token = $"crit:{bucket.Id}:{cycleKey}";
                        if (_sentTokens.Add(token))
                        {
                            alerts.Add(new QuotaAlert(
                                BucketId: bucket.Id,
                                Title: "Antigravity Quota Critical",
                                Message: $"{group.Name} {bucket.ShortWindowLabel} is down to {remPct.ToString("F0", CultureInfo.InvariantCulture)}% remaining.",
                                IsWarning: true));
                        }
                    }
                    else if (remPct <= WarningThresholdPercent)
                    {
                        var token = $"warn:{bucket.Id}:{cycleKey}";
                        if (_sentTokens.Add(token))
                        {
                            alerts.Add(new QuotaAlert(
                                BucketId: bucket.Id,
                                Title: "Antigravity Quota Low",
                                Message: $"{group.Name} {bucket.ShortWindowLabel} has {remPct.ToString("F0", CultureInfo.InvariantCulture)}% remaining.",
                                IsWarning: true));
                        }
                    }
                }

                _previous[bucket.Id] = new BucketTrackState(remPct, bucket.ResetTime);
            }
        }

        return alerts;
    }

    public void Reset()
    {
        _previous.Clear();
        _sentTokens.Clear();
    }
}
