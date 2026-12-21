using System.Globalization;
using System.Text.Json;
using LLMBudgetTracker.Core.Models;

namespace LLMBudgetTracker.Core.Services;

/// <summary>
/// Parses output from `agy usage --json`, `agy models`, and `~/.gemini/antigravity-cli/settings.json`.
/// </summary>
public static class AntigravityUsageParser
{
    public static AntigravityUsageSnapshot ParseUsageJson(
        string json,
        DateTimeOffset capturedAt,
        string? activeModel = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new JsonException("Empty output from agy usage --json.");
        }

        // Trim any stray diagnostic lines printed before the JSON object.
        var trimmed = ExtractJsonObject(json);
        using var doc = JsonDocument.Parse(trimmed);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Expected JSON object from agy usage --json.");
        }

        var status = JsonLenient.TryGetString(root, "status");
        if (!string.IsNullOrEmpty(status) &&
            !string.Equals(status, "SUCCESS", StringComparison.OrdinalIgnoreCase))
        {
            var errMsg = JsonLenient.TryGetString(root, "error")
                         ?? JsonLenient.TryGetString(root, "response")
                         ?? $"agy usage returned status '{status}'.";
            throw new InvalidOperationException(errMsg);
        }

        var description = "";
        var groups = new List<AntigravityQuotaGroup>();
        string? informationalSummary = null;

        if (root.TryGetProperty("command", out var commandProp) &&
            commandProp.ValueKind == JsonValueKind.Object &&
            commandProp.TryGetProperty("data", out var dataProp) &&
            dataProp.ValueKind == JsonValueKind.Object)
        {
            description = JsonLenient.TryGetString(dataProp, "description") ?? "";

            if (dataProp.TryGetProperty("groups", out var groupsProp) &&
                groupsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var groupEl in groupsProp.EnumerateArray())
                {
                    if (groupEl.ValueKind != JsonValueKind.Object) continue;

                    var groupName = JsonLenient.TryGetString(groupEl, "name") ?? "Quota Group";
                    var groupDesc = JsonLenient.TryGetString(groupEl, "description") ?? "";
                    var models = ParseModelsFromGroupDescription(groupDesc);
                    var buckets = new List<AntigravityQuotaBucket>();

                    if (groupEl.TryGetProperty("buckets", out var bucketsProp) &&
                        bucketsProp.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var bucketEl in bucketsProp.EnumerateArray())
                        {
                            if (bucketEl.ValueKind != JsonValueKind.Object) continue;
                            if (JsonLenient.TryGetBool(bucketEl, "disabled") == true) continue;

                            var id = JsonLenient.TryGetString(bucketEl, "id") ?? "";
                            var name = JsonLenient.TryGetString(bucketEl, "name") ?? id;
                            var window = JsonLenient.TryGetString(bucketEl, "window") ?? InferWindowFromId(id);
                            var remaining = JsonLenient.TryGetDouble(bucketEl, "remaining_fraction") ?? 1.0;
                            var resetTime = ParseOptionalResetTime(bucketEl, capturedAt);
                            var bucketDesc = JsonLenient.TryGetString(bucketEl, "description");

                            if (!string.IsNullOrEmpty(id))
                            {
                                buckets.Add(new AntigravityQuotaBucket(
                                    Id: id,
                                    Name: name,
                                    Window: window,
                                    RemainingFraction: Math.Clamp(remaining, 0.0, 1.0),
                                    ResetTime: resetTime,
                                    Description: bucketDesc));
                            }
                        }
                    }

                    // Order 5h before weekly within each group for immediate scannability.
                    buckets.Sort((a, b) => WindowSortOrder(a.Window).CompareTo(WindowSortOrder(b.Window)));

                    groups.Add(new AntigravityQuotaGroup(groupName, groupDesc, models, buckets));
                }
            }
        }

        if (groups.Count == 0)
        {
            var responseText = JsonLenient.TryGetString(root, "response");
            if (!string.IsNullOrWhiteSpace(responseText))
            {
                informationalSummary = responseText.Trim();
            }
            else if (!string.IsNullOrWhiteSpace(description))
            {
                informationalSummary = description.Trim();
            }
        }

        // Put Gemini Models first so primary Gemini quotas always appear at the top.
        groups.Sort((a, b) =>
        {
            var aPrimary = a.IsGeminiGroup ? 0 : 1;
            var bPrimary = b.IsGeminiGroup ? 0 : 1;
            return aPrimary.CompareTo(bPrimary);
        });

        return new AntigravityUsageSnapshot(
            CapturedAt: capturedAt,
            Description: description,
            Groups: groups,
            ActiveModel: activeModel,
            InformationalSummary: informationalSummary);
    }

    public static IReadOnlyList<string> ParseModelsFromGroupDescription(string? description)
    {
        if (string.IsNullOrWhiteSpace(description)) return [];

        const string prefix = "Models within this group:";
        var idx = description.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        var listText = idx >= 0 ? description[(idx + prefix.Length)..] : description;

        return listText
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(m => !string.IsNullOrWhiteSpace(m))
            .ToList();
    }

    public static IReadOnlyList<AntigravityModelVariant> ParseModelsList(string output)
    {
        if (string.IsNullOrWhiteSpace(output)) return [];

        var result = new List<AntigravityModelVariant>();
        var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("Fetching", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var tabIdx = line.IndexOf('\t');
            if (tabIdx <= 0) continue;

            var id = line[..tabIdx].Trim();
            var displayName = line[(tabIdx + 1)..].Trim();
            if (id.Length == 0 || displayName.Length == 0) continue;

            var (family, effort) = SplitDisplayName(displayName);
            result.Add(new AntigravityModelVariant(id, displayName, family, effort));
        }

        return result;
    }

    public static string? ParseActiveModelFromSettingsJson(string? settingsJson)
    {
        if (string.IsNullOrWhiteSpace(settingsJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(settingsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;

            var model = JsonLenient.TryGetString(doc.RootElement, "model");
            var effort = JsonLenient.TryGetString(doc.RootElement, "effort");
            if (string.IsNullOrWhiteSpace(model)) return null;

            if (!string.IsNullOrWhiteSpace(effort) &&
                !model.Contains('(', StringComparison.Ordinal))
            {
                return $"{model} ({Capitalize(effort)})";
            }

            return model;
        }
        catch
        {
            return null;
        }
    }

    private static DateTimeOffset? ParseOptionalResetTime(JsonElement bucketEl, DateTimeOffset capturedAt)
    {
        if (bucketEl.TryGetProperty("reset_time", out var rtProp) && rtProp.ValueKind == JsonValueKind.String)
        {
            var raw = rtProp.GetString();
            if (!string.IsNullOrWhiteSpace(raw) &&
                DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            {
                return parsed;
            }
        }

        var resetInSeconds = JsonLenient.TryGetDouble(bucketEl, "reset_in_seconds");
        if (resetInSeconds is > 0)
        {
            return capturedAt.AddSeconds(resetInSeconds.Value);
        }

        return null;
    }

    private static string ExtractJsonObject(string raw)
    {
        var start = raw.IndexOf('{');
        var end = raw.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            return raw[start..(end + 1)];
        }

        return raw.Trim();
    }

    private static string InferWindowFromId(string id)
    {
        if (id.Contains("5h", StringComparison.OrdinalIgnoreCase)) return "5h";
        if (id.Contains("weekly", StringComparison.OrdinalIgnoreCase)) return "weekly";
        if (id.Contains("daily", StringComparison.OrdinalIgnoreCase)) return "daily";
        return "";
    }

    private static int WindowSortOrder(string window) => window.ToLowerInvariant() switch
    {
        "5h" => 0,
        "daily" or "24h" or "1d" => 1,
        "weekly" or "7d" or "1w" => 2,
        _ => 3
    };

    private static (string Family, string? Effort) SplitDisplayName(string displayName)
    {
        var open = displayName.LastIndexOf('(');
        var close = displayName.LastIndexOf(')');
        if (open > 0 && close == displayName.Length - 1)
        {
            var inside = displayName[(open + 1)..close].Trim();
            var isEffort = inside.Equals("Low", StringComparison.OrdinalIgnoreCase) ||
                           inside.Equals("Medium", StringComparison.OrdinalIgnoreCase) ||
                           inside.Equals("High", StringComparison.OrdinalIgnoreCase) ||
                           inside.Equals("XHigh", StringComparison.OrdinalIgnoreCase) ||
                           inside.Equals("Extra", StringComparison.OrdinalIgnoreCase) ||
                           inside.Equals("Max", StringComparison.OrdinalIgnoreCase);
            if (isEffort)
            {
                return (displayName[..open].Trim(), inside);
            }
        }

        return (displayName, null);
    }

    private static string Capitalize(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];
}
