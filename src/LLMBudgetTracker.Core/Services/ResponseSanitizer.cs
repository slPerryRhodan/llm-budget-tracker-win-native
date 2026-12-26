using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LLMBudgetTracker.Core.Services;

public static partial class ResponseSanitizer
{
    private static readonly HashSet<string> RedactedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "access_token",
        "api_key",
        "apikey",
        "authorization",
        "email",
        "password",
        "refresh_token",
        "secret",
        "token",
        "user_email"
    };

    private static readonly JsonSerializerOptions PrettyOptions = new()
    {
        WriteIndented = true
    };

    public static string Sanitize(byte[] data)
    {
        if (data.Length == 0)
        {
            return string.Empty;
        }

        try
        {
            var node = JsonNode.Parse(data);
            if (node is JsonObject or JsonArray)
            {
                var sanitized = SanitizeNode(node);
                return sanitized?.ToJsonString(PrettyOptions) ?? string.Empty;
            }
        }
        catch
        {
            // Fall through to plain-text sanitization
        }

        string fallback;
        try
        {
            fallback = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(data);
        }
        catch
        {
            fallback = $"<{data.Length} bytes>";
        }

        return SanitizePlainText(fallback);
    }

    public static string Sanitize(string text) =>
        Sanitize(Encoding.UTF8.GetBytes(text));

    public static string TruncatedForDisplay(string text, int maxLength = 4_096)
    {
        if (text.Length <= maxLength)
        {
            return text;
        }

        return text[..maxLength] + "\n...[truncated]";
    }

    private static JsonNode? SanitizeNode(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                var sorted = new JsonObject();
                foreach (var kv in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (RedactedKeys.Contains(kv.Key))
                    {
                        sorted[kv.Key] = "[REDACTED]";
                    }
                    else
                    {
                        sorted[kv.Key] = SanitizeNode(kv.Value);
                    }
                }

                return sorted;

            case JsonArray arr:
                var newArr = new JsonArray();
                foreach (var item in arr)
                {
                    newArr.Add(SanitizeNode(item));
                }

                return newArr;

            case JsonValue val when val.TryGetValue<string>(out var str):
                return JsonValue.Create(SanitizePlainText(str));

            default:
                return node?.DeepClone();
        }
    }

    private static string SanitizePlainText(string text)
    {
        var emailRedacted = EmailRegex().Replace(text, "[REDACTED_EMAIL]");
        var bearerRedacted = BearerOrKeyRegex().Replace(emailRedacted, "[REDACTED_SECRET]");
        return TokenRegex().Replace(bearerRedacted, "[REDACTED_SECRET]");
    }

    [GeneratedRegex(@"[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}", RegexOptions.IgnoreCase)]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"(authorization|x-litellm-api-key|api[_-]?key|token|secret|password)\s*[:=]\s*[^\s,]+", RegexOptions.IgnoreCase)]
    private static partial Regex TokenRegex();

    [GeneratedRegex(@"\b(Bearer\s+[A-Za-z0-9._~+/=-]{8,}|sk-[A-Za-z0-9_-]{8,})\b", RegexOptions.IgnoreCase)]
    private static partial Regex BearerOrKeyRegex();
}
