using System.Globalization;

namespace LLMBudgetTracker.Core.Models;

public sealed record DashboardTopDay(string Date, double Spend);

public sealed record DashboardSummary(
    double TotalSpend,
    double AvgPerActiveDay,
    int ActiveDays,
    DashboardTopDay? TopDay,
    int Requests,
    int Failed,
    double FailureRate,
    int Tokens,
    int Prompt,
    int Completion,
    int CacheRead,
    double? CostPer1kTokens,
    string? TopModel);

public sealed record DailyTokenPoint(string Date, string Kind, int Value)
{
    public const string PromptKind = "Prompt";
    public const string CompletionKind = "Completion";
    public const string CacheReadKind = "Cache read";

    public string Id => $"{Date}-{Kind}";
}

public sealed record DailyRequestPoint(string Date, int Ok, int Failed)
{
    public string Id => Date;
}

public sealed record WeekdaySpend(int Weekday, double Spend)
{
    public static readonly IReadOnlyList<string> Labels = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];

    public int Id => Weekday;
    public string Label => Labels[Weekday - 1];
}

public static class DashboardStats
{
    public const string OtherName = "Other";

    public static IReadOnlyList<DailySpendData> Days(
        IReadOnlyList<DailySpendData> data,
        ModelRange range,
        DateTimeOffset now,
        TimeZoneInfo? localTimeZone = null)
    {
        var dates = range.DateRange(now, localTimeZone);
        return data.Where(d => dates.Contains(d.Date)).ToList();
    }

    public static DashboardSummary Summary(
        IReadOnlyList<DailySpendData> data,
        ModelRange range,
        DateTimeOffset now,
        TimeZoneInfo? localTimeZone = null)
    {
        var days = Days(data, range, now, localTimeZone);
        var totalSpend = days.Sum(d => d.Metrics.Spend);
        var requests = days.Sum(d => d.Metrics.ApiRequests);
        var failed = days.Sum(d => d.Metrics.FailedRequests);
        var tokens = days.Sum(d => d.Metrics.TotalTokens);
        var activeDays = days.Count(d => d.Metrics.Spend > 0 || d.Metrics.ApiRequests > 0);

        return new DashboardSummary(
            TotalSpend: totalSpend,
            AvgPerActiveDay: activeDays == 0 ? 0 : totalSpend / activeDays,
            ActiveDays: activeDays,
            TopDay: ComputeTopDay(days),
            Requests: requests,
            Failed: failed,
            FailureRate: requests > 0 ? (double)failed / requests * 100.0 : 0,
            Tokens: tokens,
            Prompt: days.Sum(d => d.Metrics.PromptTokens),
            Completion: days.Sum(d => d.Metrics.CompletionTokens),
            CacheRead: days.Sum(d => d.Metrics.CacheReadInputTokens),
            CostPer1kTokens: tokens > 0 ? totalSpend / tokens * 1000.0 : null,
            TopModel: ModelTotals(days).FirstOrDefault()?.Name);
    }

    public static IReadOnlyList<DailyTokenPoint> DailyTokens(IEnumerable<DailySpendData> days) =>
        days
            .OrderBy(d => d.Date, StringComparer.Ordinal)
            .SelectMany(day => new[]
            {
                new DailyTokenPoint(day.Date, DailyTokenPoint.PromptKind, day.Metrics.PromptTokens),
                new DailyTokenPoint(day.Date, DailyTokenPoint.CompletionKind, day.Metrics.CompletionTokens),
                new DailyTokenPoint(day.Date, DailyTokenPoint.CacheReadKind, day.Metrics.CacheReadInputTokens)
            })
            .ToList();

    public static IReadOnlyList<DailyRequestPoint> DailyRequests(IEnumerable<DailySpendData> days) =>
        days
            .OrderBy(d => d.Date, StringComparer.Ordinal)
            .Select(d => new DailyRequestPoint(d.Date, d.Metrics.SuccessfulRequests, d.Metrics.FailedRequests))
            .ToList();

    public static IReadOnlyList<DailyCostPart> ModelShare(IEnumerable<DailySpendData> days, int top)
    {
        var totals = ModelTotals(days);
        var count = Math.Max(top, 0);
        if (totals.Count <= count)
        {
            return totals;
        }

        var rest = totals.Skip(count).Sum(p => p.Spend);
        var result = totals.Take(count).ToList();
        result.Add(new DailyCostPart(OtherName, rest));
        return result;
    }

    public static IReadOnlyList<WeekdaySpend> WeekdaySpendTotals(
        IEnumerable<DailySpendData> days,
        TimeZoneInfo? localTimeZone = null)
    {
        var sums = new double[7];
        foreach (var day in days)
        {
            var date = ParseDate(day.Date, localTimeZone);
            if (date is null) continue;
            var index = ((int)date.Value.DayOfWeek + 6) % 7; // Mon=0 .. Sun=6
            sums[index] += day.Metrics.Spend;
        }

        return sums.Select((spend, idx) => new WeekdaySpend(idx + 1, spend)).ToList();
    }

    public static DateTimeOffset? ParseDate(string value, TimeZoneInfo? localTimeZone = null)
    {
        var pieces = value.Split('-');
        if (pieces.Length != 3 ||
            !int.TryParse(pieces[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var year) ||
            !int.TryParse(pieces[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var month) ||
            !int.TryParse(pieces[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var day))
        {
            return null;
        }

        if (year < 1 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return null;
        }

        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var noon = new DateTime(year, month, day, 12, 0, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(noon, tz.GetUtcOffset(noon));
    }

    private static DashboardTopDay? ComputeTopDay(IReadOnlyList<DailySpendData> days)
    {
        DailySpendData? best = null;
        foreach (var day in days)
        {
            if (day.Metrics.Spend <= 0) continue;
            if (best is null ||
                day.Metrics.Spend > best.Metrics.Spend ||
                (day.Metrics.Spend == best.Metrics.Spend &&
                 string.CompareOrdinal(day.Date, best.Date) > 0))
            {
                best = day;
            }
        }

        return best is null ? null : new DashboardTopDay(best.Date, best.Metrics.Spend);
    }

    private static IReadOnlyList<DailyCostPart> ModelTotals(IEnumerable<DailySpendData> days)
    {
        var totals = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var day in days)
        {
            var perModel = day.Breakdown?.PerModel;
            if (perModel is null) continue;
            foreach (var (name, group) in perModel)
            {
                totals[name] = totals.GetValueOrDefault(name) + group.Metrics.Spend;
            }
        }

        return DailyCostBreakdown.SortedParts(totals.Select(kv => new DailyCostPart(kv.Key, kv.Value)));
    }
}

public static class DashboardFormat
{
    public static string Dollars(double value) =>
        $"${value.ToString("F2", CultureInfo.InvariantCulture)}";

    public static string AxisDollars(double value, double maxValue) =>
        maxValue < 10
            ? $"${value.ToString("F2", CultureInfo.InvariantCulture)}"
            : $"${value.ToString("F0", CultureInfo.InvariantCulture)}";

    public static string Share(double value, double total) =>
        total > 0
            ? $"{(value / total * 100.0).ToString("F1", CultureInfo.InvariantCulture)}%"
            : "–";

    public static DateTimeOffset? LocalDate(string value) =>
        DashboardStats.ParseDate(value, TimeZoneInfo.Local);

    public static string DisplayDate(string value)
    {
        var date = LocalDate(value);
        return date is null
            ? value
            : date.Value.ToString("ddd, MMM d, yyyy", CultureInfo.CurrentCulture);
    }
}

public static class ModelSpendScale
{
    public static double Fraction(double spend, double largest)
    {
        if (largest <= 0 || !double.IsFinite(spend) || !double.IsFinite(largest))
        {
            return 0;
        }

        return Math.Min(1.0, Math.Max(0.0, spend / largest));
    }
}
