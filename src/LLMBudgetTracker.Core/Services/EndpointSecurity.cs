namespace LLMBudgetTracker.Core.Services;

public enum EndpointSecurityErrorCode
{
    InvalidUrl,
    InsecureRemoteUrl
}

public sealed class EndpointSecurityException : Exception
{
    public EndpointSecurityErrorCode Code { get; }

    public EndpointSecurityException(EndpointSecurityErrorCode code)
        : base(code switch
        {
            EndpointSecurityErrorCode.InvalidUrl => "Enter a valid LiteLLM proxy URL.",
            EndpointSecurityErrorCode.InsecureRemoteUrl => "Use HTTPS for remote proxies. HTTP is only allowed for localhost.",
            _ => "Enter a valid LiteLLM proxy URL."
        })
    {
        Code = code;
    }
}

public static class EndpointSecurity
{
    private static readonly HashSet<string> AllowedLoopbackHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "localhost",
        "127.0.0.1",
        "[::1]",
        "::1"
    };

    public static Uri NormalizedBaseUrl(string rawValue)
    {
        var trimmed = rawValue.Trim();
        if (string.IsNullOrEmpty(trimmed) ||
            !Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            throw new EndpointSecurityException(EndpointSecurityErrorCode.InvalidUrl);
        }

        var scheme = uri.Scheme.ToLowerInvariant();
        if (scheme is not ("https" or "http"))
        {
            throw new EndpointSecurityException(EndpointSecurityErrorCode.InvalidUrl);
        }

        if (string.IsNullOrEmpty(uri.Host) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new EndpointSecurityException(EndpointSecurityErrorCode.InvalidUrl);
        }

        // Reject raw strings with trailing '?' or '#' (empty query/fragment still indicates syntax present)
        if (trimmed.Contains('?') || trimmed.Contains('#'))
        {
            throw new EndpointSecurityException(EndpointSecurityErrorCode.InvalidUrl);
        }

        var host = uri.Host.ToLowerInvariant();
        if (scheme == "http" && !AllowedLoopbackHosts.Contains(host))
        {
            throw new EndpointSecurityException(EndpointSecurityErrorCode.InsecureRemoteUrl);
        }

        var builder = new UriBuilder(uri)
        {
            Scheme = scheme,
            Host = host
        };

        // Keep explicit default port behavior clean (omit :443 for https and :80 for http)
        if ((scheme == "https" && builder.Port == 443) || (scheme == "http" && builder.Port == 80))
        {
            builder.Port = -1;
        }

        var trimmedPath = builder.Path.Trim('/');
        builder.Path = string.IsNullOrEmpty(trimmedPath) ? string.Empty : "/" + trimmedPath;
        return builder.Uri;
    }

    public static string NormalizedBaseUrlString(string rawValue)
    {
        var uri = NormalizedBaseUrl(rawValue);
        return uri.AbsoluteUri.TrimEnd('/');
    }
}
