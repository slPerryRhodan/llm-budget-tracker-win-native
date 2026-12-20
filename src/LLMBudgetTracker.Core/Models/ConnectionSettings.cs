using LLMBudgetTracker.Core.Services;

namespace LLMBudgetTracker.Core.Models;

public sealed record ConnectionSettings(
    string ProxyUrl,
    string NewApiKey,
    bool ApiKeyConfigured)
{
    public bool IsFormFilled =>
        !string.IsNullOrEmpty(ProxyUrl) && (!string.IsNullOrEmpty(NewApiKey) || ApiKeyConfigured);

    /// <summary>
    /// The Credential Manager notice matters only while a key is entered or not yet saved.
    /// </summary>
    public bool ShowsKeychainNotice =>
        !ApiKeyConfigured || !string.IsNullOrEmpty(NewApiKey);

    public static bool StartsCollapsed(string savedUrl, bool apiKeyConfigured) =>
        !string.IsNullOrEmpty(savedUrl) && apiKeyConfigured;

    public bool CanSave
    {
        get
        {
            if (!IsFormFilled) return false;
            try
            {
                _ = EndpointSecurity.NormalizedBaseUrlString(ProxyUrl);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public string ApiKeyForTesting(Func<string> load)
    {
        if (!string.IsNullOrEmpty(NewApiKey))
        {
            return NewApiKey;
        }

        return load();
    }

    public void SaveApiKeyIfNeeded(Action<string> save)
    {
        if (!string.IsNullOrEmpty(NewApiKey))
        {
            save(NewApiKey);
        }
    }
}
