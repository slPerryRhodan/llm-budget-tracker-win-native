using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using LLMBudgetTracker.Core.Models;

namespace LLMBudgetTracker.Core.Services;

public enum ApiErrorKind
{
    InvalidUrl,
    HttpError
}

public sealed class ApiException : Exception
{
    public ApiErrorKind Kind { get; }
    public int? StatusCode { get; }

    public bool IsAuthFailure => StatusCode is 401 or 403;
    public bool IsRateLimited => StatusCode == 429;

    public ApiException(ApiErrorKind kind, int? statusCode = null)
        : base(kind switch
        {
            ApiErrorKind.InvalidUrl => "Invalid endpoint URL",
            ApiErrorKind.HttpError => $"Server returned HTTP {statusCode}",
            _ => "API request failed"
        })
    {
        Kind = kind;
        StatusCode = statusCode;
    }
}

public sealed record ApiResponse<T>(T Value, string RawJson, int? StatusCode)
{
    public ApiResponse<TU> Map<TU>(Func<T, TU> transform) =>
        new(transform(Value), RawJson, StatusCode);
}

public sealed record KeyInfoFetch(KeyInfoDetails? Details, string RawJson, int? StatusCode)
{
    public string? TeamId => Details?.TeamId;
}

public sealed record BudgetFetchResult(
    BudgetInfo Info,
    string RawJson,
    int? StatusCode,
    string Endpoint,
    KeyInfoFetch KeyInfo,
    string LimitSources,
    BudgetInfo? SharedTeamBudget);

public sealed class ApiService : IDisposable
{
    private const string ApiKeyHeaderField = "x-litellm-api-key";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private const int DailyActivityPageSize = 1000;
    private const int DailyActivityMaxPages = 20;

    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;
    private readonly Func<DateTimeOffset> _now;

    public ApiService(HttpClient? httpClient = null, Func<DateTimeOffset>? now = null)
    {
        _now = now ?? (() => DateTimeOffset.UtcNow);
        if (httpClient is not null)
        {
            _httpClient = httpClient;
            _ownsClient = false;
        }
        else
        {
            var handler = new SocketsHttpHandler
            {
                UseCookies = false
            };
            _httpClient = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(30)
            };
            _ownsClient = true;
        }
    }

    public async Task<ApiResponse<BudgetInfo>> FetchBudgetInfoAsync(
        string baseUrl,
        string apiKey,
        CancellationToken cancellationToken = default)
    {
        var uri = BuildEndpoint(baseUrl, "/v2/user/info");
        return await GetJsonAsync<BudgetInfo>(uri, apiKey, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Resolves the caller's effective budget across key (/key/info + budget_limits windows),
    /// team member (/team/{id}/members/me or team default member budget), team (/team/info),
    /// and user (/v2/user/info) levels, matching LiteLLM's enforcement precedence.
    /// </summary>
    public async Task<BudgetFetchResult> FetchResolvedBudgetInfoAsync(
        string baseUrl,
        string apiKey,
        CancellationToken cancellationToken = default)
    {
        var keyInfo = await FetchKeyInfoAsync(baseUrl, apiKey, cancellationToken).ConfigureAwait(false);
        var teamId = string.IsNullOrEmpty(keyInfo.TeamId) ? null : keyInfo.TeamId;
        var personal = KeyCandidates(keyInfo);
        BudgetCandidate? team = null;
        BudgetCandidate? memberSpend = null;
        var unavailable = new List<string>();

        if (teamId is not null)
        {
            var sources = await TeamCandidatesAsync(baseUrl, apiKey, teamId, cancellationToken).ConfigureAwait(false);
            if (sources.Member is not null) personal.Add(sources.Member);
            team = sources.Team;
            memberSpend = sources.MemberSpend;
            unavailable.AddRange(sources.Unavailable);
        }

        var userResult = await UserBudgetResultAsync(
            baseUrl,
            apiKey,
            toleratesTransportErrors: teamId is not null,
            cancellationToken).ConfigureAwait(false);

        var userCandidate = userResult.Value;
        if (teamId is null && userCandidate is not null && userCandidate.Info.HasBudgetLimit)
        {
            personal.Add(userCandidate);
        }

        if (teamId is not null && userResult.FailureText is not null)
        {
            unavailable.Add($"/v2/user/info: unavailable ({userResult.FailureText})");
        }

        var summaryParts = personal
            .Concat(team is null ? [] : [team])
            .Select(c => c.Summary)
            .Concat(unavailable);
        var summary = string.Join(", ", summaryParts);

        BudgetCandidate? mostLimited = null;
        foreach (var candidate in personal)
        {
            if (mostLimited is null || candidate.Info.RemainingBudget < mostLimited.Info.RemainingBudget)
            {
                mostLimited = candidate;
            }
        }

        if (mostLimited is not null)
        {
            var userId = new[] { mostLimited.Info.UserId, userCandidate?.Info.UserId, keyInfo.Details?.UserId }
                .FirstOrDefault(id => !string.IsNullOrEmpty(id)) ?? "";

            return new BudgetFetchResult(
                Info: mostLimited.Info.WithUserId(userId),
                RawJson: mostLimited.RawJson,
                StatusCode: mostLimited.StatusCode,
                Endpoint: mostLimited.Endpoint,
                KeyInfo: keyInfo,
                LimitSources: summary,
                SharedTeamBudget: null);
        }

        BudgetCandidate user;
        if (userResult.Value is not null)
        {
            user = userResult.Value;
        }
        else if (IsTransportFailure(userResult.Error) && memberSpend is not null)
        {
            user = memberSpend;
        }
        else
        {
            throw userResult.Error!;
        }

        return new BudgetFetchResult(
            Info: teamId is null ? user.Info : user.Info.WithoutBudgetLimit(),
            RawJson: user.RawJson,
            StatusCode: user.StatusCode,
            Endpoint: user.Endpoint,
            KeyInfo: keyInfo,
            LimitSources: summary,
            SharedTeamBudget: team?.Info);
    }

    public async Task<KeyInfoFetch> FetchKeyInfoAsync(
        string baseUrl,
        string apiKey,
        CancellationToken cancellationToken = default)
    {
        var uri = BuildEndpoint(baseUrl, "/key/info");
        using var request = CreateAuthenticatedRequest(uri, apiKey);
        using var response = await SendWithRequestTimeoutAsync(request, cancellationToken).ConfigureAwait(false);
        var statusCode = (int)response.StatusCode;
        var data = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);

        KeyInfoDetails? details = null;
        if (statusCode is >= 200 and < 300)
        {
            try
            {
                details = JsonSerializer.Deserialize<KeyInfoResponse>(data, JsonLenient.ApiSerializerOptions)?.Info;
            }
            catch
            {
                details = null;
            }
        }

        return new KeyInfoFetch(details, ResponseSanitizer.Sanitize(data), statusCode);
    }

    public async Task<ApiResponse<TeamInfoDetails>> FetchTeamInfoAsync(
        string baseUrl,
        string apiKey,
        string teamId,
        CancellationToken cancellationToken = default)
    {
        var uri = BuildEndpoint(baseUrl, "/team/info",
        [
            ("team_id", teamId),
            ("include_members", "false")
        ]);
        var response = await GetJsonAsync<TeamInfoResponse>(uri, apiKey, cancellationToken).ConfigureAwait(false);
        return response.Map(r => r.TeamInfo);
    }

    public async Task<ApiResponse<BudgetInfo>> FetchTeamMemberBudgetAsync(
        string baseUrl,
        string apiKey,
        string teamId,
        CancellationToken cancellationToken = default)
    {
        var uri = BuildEndpoint(baseUrl, $"/team/{Uri.EscapeDataString(teamId)}/members/me");
        var response = await GetJsonAsync<TeamMemberInfoResponse>(uri, apiKey, cancellationToken).ConfigureAwait(false);
        return response.Map(r => r.ToBudgetInfo(_now()));
    }

    public async Task<ApiResponse<IReadOnlyList<DailySpendData>>> FetchDailyActivityAsync(
        string baseUrl,
        string apiKey,
        string userId,
        DateTimeOffset startDate,
        DateTimeOffset endDate,
        CancellationToken cancellationToken = default)
    {
        var results = new List<DailySpendData>();
        var bodies = new List<string>();
        int? statusCode = null;
        var startStr = DayKeyFormatter.FormatUtc(startDate);
        var endStr = DayKeyFormatter.FormatUtc(endDate);

        for (var page = 1; page <= DailyActivityMaxPages; page++)
        {
            var uri = BuildEndpoint(baseUrl, "/user/daily/activity",
            [
                ("user_id", userId),
                ("start_date", startStr),
                ("end_date", endStr),
                ("page", page.ToString(CultureInfo.InvariantCulture)),
                ("page_size", DailyActivityPageSize.ToString(CultureInfo.InvariantCulture))
            ]);
            var daily = await GetJsonAsync<DailyActivityResponse>(uri, apiKey, cancellationToken).ConfigureAwait(false);
            statusCode = daily.StatusCode;
            bodies.Add(daily.RawJson);
            results.AddRange(daily.Value.Results);
            if (!daily.Value.HasMore)
            {
                break;
            }
        }

        return new ApiResponse<IReadOnlyList<DailySpendData>>(
            DailySpendData.CombinedByDate(results),
            string.Join("\n", bodies),
            statusCode);
    }

    private async Task<ApiResponse<T>> GetJsonAsync<T>(
        Uri uri,
        string apiKey,
        CancellationToken cancellationToken)
    {
        using var request = CreateAuthenticatedRequest(uri, apiKey);
        using var response = await SendWithRequestTimeoutAsync(request, cancellationToken).ConfigureAwait(false);
        var statusCode = (int)response.StatusCode;
        var data = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);

        if (statusCode is < 200 or >= 300)
        {
            throw new ApiException(ApiErrorKind.HttpError, statusCode);
        }

        var value = JsonSerializer.Deserialize<T>(data, JsonLenient.ApiSerializerOptions)
            ?? throw new JsonException($"Null response body decoding {typeof(T).Name}.");

        return new ApiResponse<T>(value, ResponseSanitizer.Sanitize(data), statusCode);
    }

    private async Task<HttpResponseMessage> SendWithRequestTimeoutAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(RequestTimeout);
        try
        {
            return await _httpClient.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The request timed out.");
        }
    }

    private List<BudgetCandidate> KeyCandidates(KeyInfoFetch keyInfo)
    {
        if (keyInfo.Details is null)
        {
            return [];
        }

        var list = new List<BudgetCandidate>();
        var info = keyInfo.Details.ToBudgetInfo(_now());
        if (info.HasBudgetLimit)
        {
            list.Add(new BudgetCandidate("/key/info", info, keyInfo.RawJson, keyInfo.StatusCode));
        }

        foreach (var window in keyInfo.Details.WindowBudgets())
        {
            list.Add(new BudgetCandidate(
                $"/key/info budget_limits[{window.BudgetDuration ?? ""}]",
                window,
                keyInfo.RawJson,
                keyInfo.StatusCode));
        }

        return list;
    }

    private async Task<TeamSources> TeamCandidatesAsync(
        string baseUrl,
        string apiKey,
        string teamId,
        CancellationToken cancellationToken)
    {
        var memberEndpoint = $"/team/{teamId}/members/me";
        var memberResult = await BestEffortAsync(
            () => FetchTeamMemberBudgetAsync(baseUrl, apiKey, teamId, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        var teamResult = await BestEffortAsync(
            () => FetchTeamInfoAsync(baseUrl, apiKey, teamId, cancellationToken),
            cancellationToken).ConfigureAwait(false);

        var unavailable = new List<string>();
        if (memberResult.FailureText is not null)
        {
            unavailable.Add($"{memberEndpoint}: unavailable ({memberResult.FailureText})");
        }

        if (teamResult.FailureText is not null)
        {
            unavailable.Add($"/team/info: unavailable ({teamResult.FailureText})");
        }

        var member = memberResult.Value;
        var team = teamResult.Value;

        BudgetCandidate? memberCandidate = null;
        if (member is not null)
        {
            var effective = EffectiveMemberBudget(member.Value, team?.Value);
            if (effective is not null)
            {
                memberCandidate = new BudgetCandidate(memberEndpoint, effective, member.RawJson, member.StatusCode);
            }
        }

        BudgetCandidate? teamCandidate = null;
        if (team is not null && team.Value.ToBudgetInfo().HasBudgetLimit)
        {
            teamCandidate = new BudgetCandidate("/team/info", team.Value.ToBudgetInfo(), team.RawJson, team.StatusCode);
        }

        BudgetCandidate? memberSpend = member is null
            ? null
            : new BudgetCandidate(memberEndpoint, member.Value.WithoutBudgetLimit(), member.RawJson, member.StatusCode);

        return new TeamSources(memberCandidate, memberSpend, teamCandidate, unavailable);
    }

    private static BudgetInfo? EffectiveMemberBudget(BudgetInfo member, TeamInfoDetails? team)
    {
        if (member.HasBudgetLimit)
        {
            return member;
        }

        var defaultBudget = team?.TeamMemberBudgetTable;
        if (defaultBudget?.MaxBudget is not > 0)
        {
            return null;
        }

        return new BudgetInfo(
            UserId: member.UserId,
            Spend: member.Spend,
            MaxBudget: defaultBudget.MaxBudget.Value + (member.TemporaryIncrease?.Amount ?? 0),
            BudgetDuration: defaultBudget.BudgetDuration,
            BudgetResetAt: defaultBudget.BudgetResetAt,
            UserEmail: member.UserEmail,
            TemporaryIncrease: member.TemporaryIncrease);
    }

    private async Task<BestEffortResult<BudgetCandidate>> UserBudgetResultAsync(
        string baseUrl,
        string apiKey,
        bool toleratesTransportErrors,
        CancellationToken cancellationToken)
    {
        try
        {
            var user = await FetchBudgetInfoAsync(baseUrl, apiKey, cancellationToken).ConfigureAwait(false);
            return BestEffortResult<BudgetCandidate>.Success(
                new BudgetCandidate("/v2/user/info", user.Value, user.RawJson, user.StatusCode));
        }
        catch (ApiException ex)
        {
            return BestEffortResult<BudgetCandidate>.Fail(ex);
        }
        catch (JsonException ex)
        {
            return BestEffortResult<BudgetCandidate>.Fail(ex);
        }
        catch (Exception ex) when (toleratesTransportErrors && IsTransportFailure(ex) && !cancellationToken.IsCancellationRequested)
        {
            return BestEffortResult<BudgetCandidate>.Fail(ex);
        }
    }

    private static async Task<BestEffortResult<T>> BestEffortAsync<T>(
        Func<Task<T>> operation,
        CancellationToken cancellationToken)
    {
        try
        {
            return BestEffortResult<T>.Success(await operation().ConfigureAwait(false));
        }
        catch (ApiException ex)
        {
            return BestEffortResult<T>.Fail(ex);
        }
        catch (JsonException ex)
        {
            return BestEffortResult<T>.Fail(ex);
        }
        catch (Exception ex) when (IsTransportFailure(ex) && !cancellationToken.IsCancellationRequested)
        {
            return BestEffortResult<T>.Fail(ex);
        }
    }

    private static bool IsTransportFailure(Exception? ex) =>
        ex is HttpRequestException or TimeoutException or TaskCanceledException;

    private static Uri BuildEndpoint(
        string baseUrl,
        string path,
        IReadOnlyList<(string Key, string Value)>? queryParams = null)
    {
        var normalized = EndpointSecurity.NormalizedBaseUrl(baseUrl);
        var builder = new UriBuilder(normalized);
        var basePath = builder.Path.Trim('/');
        var sanitizedPath = path.Trim('/');
        var segments = new[] { basePath, sanitizedPath }.Where(s => !string.IsNullOrEmpty(s));
        builder.Path = "/" + string.Join("/", segments);

        if (queryParams is { Count: > 0 })
        {
            builder.Query = string.Join("&", queryParams.Select(p =>
                $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));
        }

        return builder.Uri;
    }

    private static HttpRequestMessage CreateAuthenticatedRequest(Uri uri, string apiKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation(ApiKeyHeaderField, apiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _httpClient.Dispose();
        }
    }

    private sealed record BudgetCandidate(string Endpoint, BudgetInfo Info, string RawJson, int? StatusCode)
    {
        public string Summary =>
            $"{Endpoint}: ${Info.Spend.ToString("F2", CultureInfo.InvariantCulture)} of ${(Info.MaxBudget ?? 0).ToString("F2", CultureInfo.InvariantCulture)}";
    }

    private sealed record TeamSources(
        BudgetCandidate? Member,
        BudgetCandidate? MemberSpend,
        BudgetCandidate? Team,
        IReadOnlyList<string> Unavailable);

    private readonly record struct BestEffortResult<T>(T? Value, Exception? Error)
    {
        public static BestEffortResult<T> Success(T value) => new(value, null);
        public static BestEffortResult<T> Fail(Exception error) => new(default, error);

        public string? FailureText => Error switch
        {
            null => null,
            ApiException apiEx => apiEx.Message,
            HttpRequestException httpEx => httpEx.Message,
            TimeoutException timeoutEx => timeoutEx.Message,
            _ => "invalid response"
        };
    }
}
