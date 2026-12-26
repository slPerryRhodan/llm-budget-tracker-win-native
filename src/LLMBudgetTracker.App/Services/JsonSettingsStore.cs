using System.Globalization;
using System.IO;
using System.Text.Json;
using LLMBudgetTracker.Core.Services;

namespace LLMBudgetTracker.App.Services;

/// <summary>
/// Atomic JSON file-backed preference store replacing macOS UserDefaults.standard.
/// Stored in %LOCALAPPDATA%\LLMBudgetTracker\settings.json with debounced disk writes
/// to keep UI drags/sliders stutter-free and guaranteed flush on shutdown.
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore, IDisposable
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    private readonly string _filePath;
    private readonly TimeSpan _saveDebounce;
    private readonly object _gate = new();
    private Dictionary<string, JsonElement> _values = new(StringComparer.Ordinal);
    private CancellationTokenSource? _pendingSaveCts;
    private bool _dirty;
    private bool _disposed;

    public JsonSettingsStore(string? appDataRoot = null, TimeSpan? saveDebounce = null)
    {
        var root = appDataRoot ?? AppDataPaths.RootDirectory;
        _filePath = Path.Combine(root, "settings.json");
        _saveDebounce = saveDebounce ?? TimeSpan.FromMilliseconds(250);
        Load();
    }

    public string? GetString(string key)
    {
        lock (_gate)
        {
            return _values.TryGetValue(key, out var el) && el.ValueKind == JsonValueKind.String
                ? el.GetString()
                : null;
        }
    }

    public void SetString(string key, string value) => SetRaw(key, JsonSerializer.SerializeToElement(value));

    public int? GetInt(string key)
    {
        lock (_gate)
        {
            return _values.TryGetValue(key, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var val)
                ? val
                : null;
        }
    }

    public void SetInt(string key, int value) => SetRaw(key, JsonSerializer.SerializeToElement(value));

    public double? GetDouble(string key)
    {
        lock (_gate)
        {
            return _values.TryGetValue(key, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var val)
                ? val
                : null;
        }
    }

    public void SetDouble(string key, double value) => SetRaw(key, JsonSerializer.SerializeToElement(value));

    public bool? GetBool(string key)
    {
        lock (_gate)
        {
            if (!_values.TryGetValue(key, out var el)) return null;
            return el.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null
            };
        }
    }

    public void SetBool(string key, bool value) => SetRaw(key, JsonSerializer.SerializeToElement(value));

    public DateTimeOffset? GetDateTimeOffset(string key)
    {
        var raw = GetString(key);
        if (raw is null) return null;
        return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto)
            ? dto
            : null;
    }

    public void SetDateTimeOffset(string key, DateTimeOffset value) =>
        SetString(key, value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));

    public void Remove(string key)
    {
        lock (_gate)
        {
            if (_values.Remove(key))
            {
                ScheduleSaveLocked();
            }
        }
    }

    public void RemoveAll()
    {
        lock (_gate)
        {
            _pendingSaveCts?.Cancel();
            _pendingSaveCts = null;
            _dirty = false;
            _values.Clear();
            if (File.Exists(_filePath))
            {
                try
                {
                    File.Delete(_filePath);
                }
                catch
                {
                }
            }
        }
    }

    public void Flush()
    {
        string? jsonToWrite = null;
        lock (_gate)
        {
            _pendingSaveCts?.Cancel();
            _pendingSaveCts = null;
            if (!_dirty) return;
            _dirty = false;
            jsonToWrite = JsonSerializer.Serialize(_values, WriteOptions);
        }

        if (jsonToWrite is not null)
        {
            WriteAtomic(jsonToWrite);
        }
    }

    public void Dispose()
    {
        Flush();
        lock (_gate)
        {
            _disposed = true;
            _pendingSaveCts?.Cancel();
            _pendingSaveCts = null;
        }
    }

    private void SetRaw(string key, JsonElement element)
    {
        lock (_gate)
        {
            _values[key] = element;
            ScheduleSaveLocked();
        }
    }

    private void ScheduleSaveLocked()
    {
        if (_disposed) return;

        if (_saveDebounce <= TimeSpan.Zero)
        {
            _dirty = false;
            var immediateJson = JsonSerializer.Serialize(_values, WriteOptions);
            WriteAtomic(immediateJson);
            return;
        }

        _dirty = true;
        _pendingSaveCts?.Cancel();
        var cts = new CancellationTokenSource();
        _pendingSaveCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(_saveDebounce, cts.Token).ConfigureAwait(false);
                if (cts.Token.IsCancellationRequested) return;

                string? jsonToWrite = null;
                lock (_gate)
                {
                    if (!_dirty || cts.Token.IsCancellationRequested) return;
                    _dirty = false;
                    jsonToWrite = JsonSerializer.Serialize(_values, WriteOptions);
                }

                if (jsonToWrite is not null)
                {
                    WriteAtomic(jsonToWrite);
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_pendingSaveCts, cts))
                    {
                        _pendingSaveCts = null;
                    }
                }

                cts.Dispose();
            }
        });
    }

    private void Load()
    {
        lock (_gate)
        {
            if (!File.Exists(_filePath)) return;
            try
            {
                var json = File.ReadAllText(_filePath);
                var parsed = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json);
                if (parsed is not null)
                {
                    _values = new Dictionary<string, JsonElement>(parsed, StringComparer.Ordinal);
                }
            }
            catch
            {
                _values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            }
        }
    }

    private void WriteAtomic(string json)
    {
        try
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var tmp = _filePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _filePath, overwrite: true);
        }
        catch
        {
            // Ignore transient disk write failure
        }
    }
}
