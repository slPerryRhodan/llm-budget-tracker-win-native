namespace LLMBudgetTracker.Core.Models;

public sealed record DailyCostPart(string Name, double Spend)
{
    public string Id => Name;
}

public sealed record DailyCostRow(
    string Date,
    double Total,
    IReadOnlyList<DailyCostPart> Parts,
    bool PartsExceedTotal)
{
    public string Id => Date;
}

public static class DailyCostBreakdown
{
    public const double Tolerance = 0.005;
    public const string OtherName = "Other / unattributed";
    public const string UnattributedName = "Unattributed";

    public static IReadOnlyList<DailyCostRow> Rows(
        IReadOnlyList<DailySpendData> data,
        ModelRange range,
        DateTimeOffset now,
        TimeZoneInfo? localTimeZone = null) =>
        DashboardStats.Days(data, range, now, localTimeZone)
            .OrderByDescending(d => d.Date, StringComparer.Ordinal)
            .Select(Row)
            .ToList();

    public static DailyCostRow Row(DailySpendData day)
    {
        var total = day.Metrics.Spend;
        var perModel = day.Breakdown?.PerModel;
        if (perModel is null || perModel.Count == 0)
        {
            IReadOnlyList<DailyCostPart> emptyOrUnattributed = total == 0
                ? []
                : [new DailyCostPart(UnattributedName, total)];
            return new DailyCostRow(day.Date, total, emptyOrUnattributed, PartsExceedTotal: false);
        }

        var parts = SortedParts(perModel.Select(kv => new DailyCostPart(kv.Key, kv.Value.Metrics.Spend))).ToList();
        var difference = total - parts.Sum(p => p.Spend);
        if (difference > Tolerance)
        {
            parts.Add(new DailyCostPart(OtherName, difference));
        }

        return new DailyCostRow(
            day.Date,
            total,
            parts,
            PartsExceedTotal: difference < -Tolerance);
    }

    public static double RangeTotal(IEnumerable<DailyCostRow> rows) =>
        rows.Sum(r => r.Total);

    public static IReadOnlyList<DailyCostPart> SortedParts(IEnumerable<DailyCostPart> parts) =>
        parts
            .Where(p => p.Spend != 0)
            .OrderByDescending(p => p.Spend)
            .ThenBy(p => p.Name, StringComparer.Ordinal)
            .ToList();
}
