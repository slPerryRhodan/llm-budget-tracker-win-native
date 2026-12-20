using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using LLMBudgetTracker.Core.Models;

namespace LLMBudgetTracker.Core.Services;

public sealed class RequestLogger : ObservableObject
{
    private const string Key = StorageKeys.DevLog.Requests;
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);
    private const int MaxEntries = 100;

    private readonly IEncryptedStore _store;
    private readonly Func<DateTimeOffset> _now;
    private CancellationTokenSource? _saveCts;

    public ObservableCollection<ApiRequestLog> Logs { get; } = [];

    public RequestLogger(IEncryptedStore store, Func<DateTimeOffset>? now = null)
    {
        _store = store;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        Load();
    }

    public void Add(ApiRequestLog log)
    {
        PruneOld();
        Logs.Insert(0, log);
        while (Logs.Count > MaxEntries)
        {
            Logs.RemoveAt(Logs.Count - 1);
        }

        ScheduleSave();
    }

    public void Clear()
    {
        _saveCts?.Cancel();
        _saveCts = null;
        Logs.Clear();
        _store.Remove(Key);
    }

    private void PruneOld()
    {
        var cutoff = _now() - MaxAge;
        var kept = Logs
            .Where(l => l.Timestamp > cutoff)
            .OrderByDescending(l => l.Timestamp)
            .Take(MaxEntries)
            .ToList();

        Logs.Clear();
        foreach (var item in kept)
        {
            Logs.Add(item);
        }
    }

    private void ScheduleSave()
    {
        _saveCts?.Cancel();
        var cts = new CancellationTokenSource();
        _saveCts = cts;
        var snapshot = Logs.ToList();

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(500, cts.Token).ConfigureAwait(false);
                if (!cts.Token.IsCancellationRequested)
                {
                    SaveSnapshot(snapshot);
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    private void Load()
    {
        byte[]? data;
        try
        {
            data = _store.GetData(Key);
        }
        catch (EncryptedStoreException ex) when (
            ex.Code is EncryptedStoreErrorCode.DecryptionFailed or EncryptedStoreErrorCode.KeyUnavailable)
        {
            _store.Remove(Key);
            return;
        }
        catch
        {
            return;
        }

        if (data is null)
        {
            return;
        }

        List<ApiRequestLog>? decoded;
        try
        {
            decoded = JsonSerializer.Deserialize<List<ApiRequestLog>>(data);
        }
        catch
        {
            _store.Remove(Key);
            return;
        }

        if (decoded is null)
        {
            _store.Remove(Key);
            return;
        }

        var cutoff = _now() - MaxAge;
        foreach (var item in decoded
                     .Where(l => l.Timestamp > cutoff)
                     .OrderByDescending(l => l.Timestamp)
                     .Take(MaxEntries))
        {
            Logs.Add(item);
        }
    }

    private void SaveSnapshot(IReadOnlyList<ApiRequestLog> snapshot)
    {
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot);
            _store.Set(bytes, Key);
        }
        catch
        {
            // Non-fatal diagnostic log persistence error
        }
    }
}
