using System.Text.Json;
using LLMBudgetTracker.Core.Models;

namespace LLMBudgetTracker.Core.Services;

/// <summary>
/// Persists periodic Antigravity quota snapshots encrypted via IEncryptedStore
/// with 30-day retention and duplicate-sample suppression.
/// </summary>
public static class AntigravitySnapshotCache
{
    private const int RetentionDays = 30;
    private const int MaxEntries = 4000;
    private static readonly TimeSpan MinIdenticalSpacing = TimeSpan.FromMinutes(10);

    private sealed record Envelope(int Version, IReadOnlyList<AntigravityHistoryEntry> Entries);

    public static IReadOnlyList<AntigravityHistoryEntry> Load(IEncryptedStore store)
    {
        const string key = StorageKeys.Antigravity.SnapshotsCache;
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

        if (data is null) return [];

        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(data, JsonLenient.ApiSerializerOptions);
            if (envelope is { Version: 1, Entries: not null })
            {
                return envelope.Entries.OrderBy(e => e.CapturedAtUtc).ToList();
            }
        }
        catch
        {
            // Fall through to remove corrupt cache
        }

        store.Remove(key);
        return [];
    }

    public static IReadOnlyList<AntigravityHistoryEntry> Record(
        IEncryptedStore store,
        IReadOnlyList<AntigravityHistoryEntry> existing,
        AntigravityUsageSnapshot snapshot)
    {
        if (snapshot.AllBuckets.Count == 0)
        {
            return existing;
        }

        var nowUtc = snapshot.CapturedAt.ToUniversalTime();
        var fractions = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var resets = new Dictionary<string, DateTimeOffset?>(StringComparer.OrdinalIgnoreCase);
        foreach (var bucket in snapshot.AllBuckets)
        {
            fractions[bucket.Id] = bucket.ClampedRemaining;
            resets[bucket.Id] = bucket.ResetTime?.ToUniversalTime();
        }

        var candidate = new AntigravityHistoryEntry(nowUtc, fractions, resets);
        var cutoff = nowUtc.AddDays(-RetentionDays);

        var list = existing
            .Where(e => e.CapturedAtUtc >= cutoff)
            .OrderBy(e => e.CapturedAtUtc)
            .ToList();

        if (list.Count > 0 && IsRedundant(list[^1], candidate))
        {
            // Keep history lean when user clicks Refresh repeatedly without quota changes.
            list[^1] = candidate;
        }
        else
        {
            list.Add(candidate);
        }

        if (list.Count > MaxEntries)
        {
            list = list.Skip(list.Count - MaxEntries).ToList();
        }

        Save(store, list);
        return list;
    }

    public static void Save(IEncryptedStore store, IReadOnlyList<AntigravityHistoryEntry> entries)
    {
        const string key = StorageKeys.Antigravity.SnapshotsCache;
        try
        {
            var encoded = JsonSerializer.SerializeToUtf8Bytes(new Envelope(1, entries), JsonLenient.ApiSerializerOptions);
            store.Set(encoded, key);
        }
        catch
        {
            store.Remove(key);
        }
    }

    public static void Clear(IEncryptedStore store) =>
        store.Remove(StorageKeys.Antigravity.SnapshotsCache);

    private static bool IsRedundant(AntigravityHistoryEntry previous, AntigravityHistoryEntry next)
    {
        if ((next.CapturedAtUtc - previous.CapturedAtUtc) >= MinIdenticalSpacing)
        {
            return false;
        }

        if (previous.RemainingFractions.Count != next.RemainingFractions.Count)
        {
            return false;
        }

        foreach (var (id, val) in next.RemainingFractions)
        {
            if (!previous.RemainingFractions.TryGetValue(id, out var prevVal))
            {
                return false;
            }

            if (Math.Abs(prevVal - val) > 0.002)
            {
                return false;
            }
        }

        return true;
    }
}
