using System.Text.Json;
using LLMBudgetTracker.Core.Models;

namespace LLMBudgetTracker.Core.Services;

public static class DailyActivityCache
{
    private const int RefetchGraceDays = 2;
    private const int FloorDays = 32;
    private const int RetentionDays = 62;

    public static IReadOnlyList<DailySpendData> Load(IEncryptedStore store, string? userId = null)
    {
        const string key = StorageKeys.App.DailyActivityCache;
        byte[]? data;
        try
        {
            data = store.GetData(key);
        }
        catch (EncryptedStoreException ex) when (
            ex.Code is EncryptedStoreErrorCode.DecryptionFailed or EncryptedStoreErrorCode.KeyUnavailable)
        {
            store.Remove(key);
            return [];
        }
        catch
        {
            return [];
        }

        if (data is null)
        {
            return [];
        }

        try
        {
            var envelope = JsonSerializer.Deserialize<CachedActivityEnvelope>(data, JsonLenient.ApiSerializerOptions);
            var items = envelope?.ItemsForUser(userId);
            if (items is not null)
            {
                return items;
            }
        }
        catch
        {
            // Fall through to remove corrupt cache
        }

        store.Remove(key);
        return [];
    }

    public static void Save(IEncryptedStore store, IReadOnlyList<DailySpendData> items, string userId)
    {
        const string key = StorageKeys.App.DailyActivityCache;
        var envelope = new CachedActivityEnvelope(userId, items);
        try
        {
            var encoded = JsonSerializer.SerializeToUtf8Bytes(envelope, JsonLenient.ApiSerializerOptions);
            store.Set(encoded, key);
        }
        catch
        {
            store.Remove(key);
        }
    }

    public static void Clear(IEncryptedStore store) =>
        store.Remove(StorageKeys.App.DailyActivityCache);

    public static DateTimeOffset FetchStartDate(DateTimeOffset today, IReadOnlyList<DailySpendData> cache)
    {
        var todayUtc = new DateTimeOffset(today.UtcDateTime.Date, TimeSpan.Zero);
        var floor = todayUtc.AddDays(-FloorDays);
        if (cache.Count == 0)
        {
            return floor;
        }

        var lastDateStr = cache.Select(c => c.Date).Max(StringComparer.Ordinal) ?? "";
        var cacheMax = DayKeyFormatter.ParseUtc(lastDateStr) ?? floor;
        var grace = cacheMax.AddDays(-RefetchGraceDays);
        return grace > floor ? grace : floor;
    }

    public static IReadOnlyList<DailySpendData> Merge(
        IReadOnlyList<DailySpendData> cache,
        IReadOnlyList<DailySpendData> fetched,
        DateTimeOffset startDate,
        DateTimeOffset today)
    {
        var merged = new Dictionary<string, DailySpendData>(StringComparer.Ordinal);
        foreach (var entry in cache)
        {
            if (!string.IsNullOrEmpty(entry.Date))
            {
                merged[entry.Date] = entry;
            }
        }

        foreach (var entry in fetched)
        {
            if (!string.IsNullOrEmpty(entry.Date))
            {
                merged[entry.Date] = entry;
            }
        }

        var cursor = DateOnly.FromDateTime(startDate.UtcDateTime.Date);
        var end = DateOnly.FromDateTime(today.UtcDateTime.Date);
        while (cursor <= end)
        {
            var key = DayKeyFormatter.FormatDateOnly(cursor);
            if (!merged.ContainsKey(key))
            {
                merged[key] = new DailySpendData(key, new SpendMetrics(), Breakdown: null);
            }

            cursor = cursor.AddDays(1);
        }

        var cutoff = DateOnly.FromDateTime(today.UtcDateTime.Date).AddDays(-RetentionDays);
        var cutoffStr = DayKeyFormatter.FormatDateOnly(cutoff);

        return merged.Values
            .Where(v => string.CompareOrdinal(v.Date, cutoffStr) >= 0)
            .OrderBy(v => v.Date, StringComparer.Ordinal)
            .ToList();
    }
}
