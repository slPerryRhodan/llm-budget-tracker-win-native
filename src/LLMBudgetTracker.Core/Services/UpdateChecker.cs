using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using LLMBudgetTracker.Core.Models;

namespace LLMBudgetTracker.Core.Services;

public enum UpdateCheckErrorCode
{
    InvalidUrl,
    InvalidResponse,
    HttpStatus,
    InvalidRelease
}

public sealed class UpdateCheckException : Exception
{
    public UpdateCheckErrorCode Code { get; }
    public int? StatusCode { get; }

    public UpdateCheckException(UpdateCheckErrorCode code, int? statusCode = null)
        : base(code switch
        {
            UpdateCheckErrorCode.HttpStatus => $"Update check returned HTTP {statusCode}",
            _ => $"Update check failed ({code})"
        })
    {
        Code = code;
        StatusCode = statusCode;
    }
}

public sealed class UpdateChecker : IUpdateChecking, IDisposable
{
    public const string DefaultLatestReleaseUrl =
        "https://api.github.com/repos/slPerryRhodan/llm-budget-tracker-win-native/releases/latest";

    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    public static string AppVersion
    {
        get
        {
            var entry = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
            var info = entry.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
            {
                var plusIdx = info.IndexOf('+');
                return plusIdx >= 0 ? info[..plusIdx] : info;
            }

            var ver = entry.GetName().Version;
            return ver is null ? "0.0.0" : $"{ver.Major}.{ver.Minor}.{ver.Build}";
        }
    }

    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;
    private readonly string _releaseUrl;
    private readonly string _userAgent;

    public UpdateChecker(
        string? version = null,
        string releaseUrl = DefaultLatestReleaseUrl,
        HttpClient? httpClient = null)
    {
        _releaseUrl = releaseUrl;
        _userAgent = $"LLMBudgetTracker/{version ?? AppVersion}";
        if (httpClient is not null)
        {
            _httpClient = httpClient;
            _ownsClient = false;
        }
        else
        {
            var handler = new SocketsHttpHandler
            {
                UseCookies = false,
                AllowAutoRedirect = true
            };
            _httpClient = new HttpClient(handler)
            {
                Timeout = RequestTimeout
            };
            _ownsClient = true;
        }
    }

    public HttpRequestMessage MakeRequest()
    {
        if (!Uri.TryCreate(_releaseUrl, UriKind.Absolute, out var uri))
        {
            throw new UpdateCheckException(UpdateCheckErrorCode.InvalidUrl);
        }

        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        return request;
    }

    public async Task<ReleaseInfo> FetchLatestReleaseAsync(CancellationToken cancellationToken = default)
    {
        using var request = MakeRequest();
        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var statusCode = (int)response.StatusCode;
        if (statusCode != 200)
        {
            throw new UpdateCheckException(UpdateCheckErrorCode.HttpStatus, statusCode);
        }

        var data = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        return DecodeRelease(data);
    }

    public static ReleaseInfo DecodeRelease(byte[] data)
    {
        GitHubReleasePayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<GitHubReleasePayload>(data);
        }
        catch
        {
            throw new UpdateCheckException(UpdateCheckErrorCode.InvalidRelease);
        }

        if (payload?.TagName is null || payload.PublishedAt is null)
        {
            throw new UpdateCheckException(UpdateCheckErrorCode.InvalidRelease);
        }

        string? installerName = null;
        string? installerUrl = null;
        string? checksumsUrl = null;

        if (payload.Assets is not null)
        {
            foreach (var asset in payload.Assets)
            {
                if (string.IsNullOrWhiteSpace(asset.Name) || string.IsNullOrWhiteSpace(asset.BrowserDownloadUrl))
                {
                    continue;
                }

                if (installerUrl is null &&
                    asset.Name.StartsWith("LLMBudgetTracker-Setup-", StringComparison.OrdinalIgnoreCase) &&
                    asset.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    installerName = asset.Name;
                    installerUrl = asset.BrowserDownloadUrl;
                }
                else if (checksumsUrl is null &&
                         string.Equals(asset.Name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    checksumsUrl = asset.BrowserDownloadUrl;
                }
            }
        }

        return UpdatePolicy.Release(
                   payload.TagName,
                   payload.PublishedAt,
                   payload.HtmlUrl,
                   installerName,
                   installerUrl,
                   checksumsUrl)
            ?? throw new UpdateCheckException(UpdateCheckErrorCode.InvalidRelease);
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _httpClient.Dispose();
        }
    }

    private sealed record GitHubReleaseAsset(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("browser_download_url")] string? BrowserDownloadUrl);

    private sealed record GitHubReleasePayload(
        [property: JsonPropertyName("tag_name")] string? TagName,
        [property: JsonPropertyName("published_at")] string? PublishedAt,
        [property: JsonPropertyName("html_url")] string? HtmlUrl,
        [property: JsonPropertyName("assets")] List<GitHubReleaseAsset>? Assets);
}
