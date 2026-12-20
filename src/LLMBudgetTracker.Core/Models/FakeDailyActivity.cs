namespace LLMBudgetTracker.Core.Models;

public static class FakeDailyActivity
{
    public static readonly IReadOnlyList<string> ModelGroups =
    [
        "Claude Opus 5.5",
        "Claude Sonnet 5.5",
        "Kimi K3.1 Pro",
        "Claude Haiku 5.5",
        "DeepSeek V4.1 Flash 1017",
        "GLM-5.3",
        "GLM-5.3-Flash"
    ];

    public static IReadOnlyList<DailySpendData> Generate(
        int daysPassed,
        double totalSpend,
        DateTimeOffset? now = null,
        Random? random = null)
    {
        if (daysPassed <= 0)
        {
            return [];
        }

        var rng = random ?? Random.Shared;
        var reference = now ?? DateTimeOffset.UtcNow;

        var weights = new double[daysPassed];
        var totalWeight = 0.0;
        for (var i = 0; i < daysPassed; i++)
        {
            weights[i] = 0.5 + rng.NextDouble();
            totalWeight += weights[i];
        }

        totalWeight = Math.Max(totalWeight, 0.0001);

        var result = new List<DailySpendData>(daysPassed);
        for (var i = 0; i < daysPassed; i++)
        {
            var daysBack = daysPassed - i - 1;
            var date = reference.AddDays(-daysBack);
            var spend = totalSpend > 0
                ? Math.Max(0.001, totalSpend * (weights[i] / totalWeight))
                : totalSpend / daysPassed;

            var prompt = rng.Next(500, 5001);
            var completion = rng.Next(100, 1001);
            var cacheRead = rng.Next(0, 2001);
            var cacheWrite = rng.Next(0, 501);
            var success = rng.Next(5, 41);
            var failed = rng.Next(0, 4);

            var total = new SpendMetrics(
                Spend: spend,
                PromptTokens: prompt,
                CompletionTokens: completion,
                CacheReadInputTokens: cacheRead,
                CacheCreationInputTokens: cacheWrite,
                TotalTokens: prompt + completion + cacheRead + cacheWrite,
                SuccessfulRequests: success,
                FailedRequests: failed,
                ApiRequests: success + failed);

            result.Add(new DailySpendData(
                Date: DayKeyFormatter.FormatUtc(date),
                Metrics: total,
                Breakdown: new DailyBreakdown(BuildBreakdown(total, rng))));
        }

        return result;
    }

    private static Dictionary<string, ModelGroupBreakdown> BuildBreakdown(SpendMetrics total, Random rng)
    {
        var names = ModelGroups;
        var shares = new double[names.Count];
        var totalShare = 0.0;
        for (var i = 0; i < names.Count; i++)
        {
            shares[i] = 0.1 + rng.NextDouble() * 0.9;
            totalShare += shares[i];
        }

        totalShare = Math.Max(totalShare, 0.0001);
        var fractions = shares.Select(s => s / totalShare).ToArray();

        int[] Partition(int value)
        {
            var remaining = value;
            var parts = new int[fractions.Length];
            for (var idx = 0; idx < fractions.Length; idx++)
            {
                if (idx == fractions.Length - 1)
                {
                    parts[idx] = Math.Max(0, remaining);
                }
                else
                {
                    var share = (int)Math.Round(value * fractions[idx], MidpointRounding.AwayFromZero);
                    var clamped = Math.Max(0, Math.Min(share, remaining));
                    parts[idx] = clamped;
                    remaining -= clamped;
                }
            }

            return parts;
        }

        var promptParts = Partition(total.PromptTokens);
        var completionParts = Partition(total.CompletionTokens);
        var cacheReadParts = Partition(total.CacheReadInputTokens);
        var cacheWriteParts = Partition(total.CacheCreationInputTokens);
        var successParts = Partition(total.SuccessfulRequests);
        var failedParts = Partition(total.FailedRequests);

        var result = new Dictionary<string, ModelGroupBreakdown>(names.Count, StringComparer.Ordinal);
        for (var idx = 0; idx < names.Count; idx++)
        {
            var spendShare = total.Spend * fractions[idx];
            var prompt = promptParts[idx];
            var completion = completionParts[idx];
            var cacheRead = cacheReadParts[idx];
            var cacheWrite = cacheWriteParts[idx];
            var success = successParts[idx];
            var failed = failedParts[idx];

            var metrics = new SpendMetrics(
                Spend: spendShare,
                PromptTokens: prompt,
                CompletionTokens: completion,
                CacheReadInputTokens: cacheRead,
                CacheCreationInputTokens: cacheWrite,
                TotalTokens: prompt + completion + cacheRead + cacheWrite,
                SuccessfulRequests: success,
                FailedRequests: failed,
                ApiRequests: success + failed);

            result[names[idx]] = new ModelGroupBreakdown(metrics);
        }

        return result;
    }
}
