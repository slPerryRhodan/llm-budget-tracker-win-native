using System.Globalization;
using System.IO;
using System.Text.Json;
using LLMBudgetTracker.Core.Services;

namespace LLMBudgetTracker.App.Services;

/// <summary>
/// Atomic JSON file-backed preference store replacing macOS UserDefaults.standard.
/// Stored in %LOCALAPPDATA%\LLMBudgetTracker\settings.json.
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private readonly string _filePath;
    private readonly object _gate = new();
    private Dictionary<string, JsonElement> _values = new(StringComparer.Ordinal);

    public JsonSettingsStore(string? appDataRoot = null)
    {
        var root = appDataRoot ?? AppDataPaths.RootDirectory;
        _filePath = Path.Combine(root, "settings.json");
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
                Save();
            }
        }
    }

    public void RemoveAll()
    {
        lock (_gate)
        {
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

    private void SetRaw(string key, JsonElement element)
    {
        lock (_gate)
        {
            _values[key] = element;
            Save();
        }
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

    private void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(_values, new JsonSerializerOptions { WriteIndented = true });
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
