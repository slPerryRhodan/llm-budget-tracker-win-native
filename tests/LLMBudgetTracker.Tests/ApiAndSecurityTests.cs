using System.Net;
using System.Text;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;
using Xunit;

namespace LLMBudgetTracker.Tests;

public sealed class ApiAndSecurityTests
{
    [Theory]
    [InlineData("https://proxy.example.com/", "https://proxy.example.com")]
    [InlineData("https://PROXY.example.com/v1/", "https://proxy.example.com/v1")]
    [InlineData("http://localhost:4000/", "http://localhost:4000")]
    [InlineData("http://127.0.0.1:4000/api/", "http://127.0.0.1:4000/api")]
    [InlineData("http://[::1]:4000", "http://[::1]:4000")]
    public void EndpointSecurity_NormalizesValidUrls(string input, string expected)
    {
        Assert.Equal(expected, EndpointSecurity.NormalizedBaseUrlString(input));
    }

    [Fact]
    public void EndpointSecurity_RejectsInsecureRemoteHttp()
    {
        var ex = Assert.Throws<EndpointSecurityException>(() =>
            EndpointSecurity.NormalizedBaseUrl("http://proxy.example.com"));
        Assert.Equal(EndpointSecurityErrorCode.InsecureRemoteUrl, ex.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ftp://proxy.example.com")]
    [InlineData("https://user:pass@proxy.example.com")]
    [InlineData("https://proxy.example.com?foo=bar")]
    [InlineData("https://proxy.example.com#section")]
    public void EndpointSecurity_RejectsMalformedOrDisallowedUrls(string input)
    {
        var ex = Assert.Throws<EndpointSecurityException>(() =>
            EndpointSecurity.NormalizedBaseUrl(input));
        Assert.Equal(EndpointSecurityErrorCode.InvalidUrl, ex.Code);
    }

    [Fact]
    public void ResponseSanitizer_RedactsSensitiveJsonKeysAndPlainText()
    {
        const string json = """{"user_id":"u1","api_key":"sk-123","user_email":"alice@example.com","nested":{"secret":"xyz"}}""";
        var sanitized = ResponseSanitizer.Sanitize(json);

        Assert.DoesNotContain("sk-123", sanitized);
        Assert.DoesNotContain("alice@example.com", sanitized);
        Assert.DoesNotContain("xyz", sanitized);
        Assert.Contains("[REDACTED]", sanitized);

        var plain = ResponseSanitizer.Sanitize("Contact bob@example.com with x-litellm-api-key: sk-999");
        Assert.DoesNotContain("bob@example.com", plain);
        Assert.DoesNotContain("sk-999", plain);
        Assert.Contains("[REDACTED_EMAIL]", plain);
        Assert.Contains("[REDACTED_SECRET]", plain);

        // JSON string leaf values inside non-redacted keys must also be sanitized
        const string leafJson = """{"user_id":"alice@company.com","message":"Failed with Bearer secretToken12345 and sk-live123456789"}""";
        var sanitizedLeaf = ResponseSanitizer.Sanitize(leafJson);
        Assert.DoesNotContain("alice@company.com", sanitizedLeaf);
        Assert.DoesNotContain("secretToken12345", sanitizedLeaf);
        Assert.DoesNotContain("sk-live123456789", sanitizedLeaf);
        Assert.Contains("[REDACTED_EMAIL]", sanitizedLeaf);
        Assert.Contains("[REDACTED_SECRET]", sanitizedLeaf);
    }

    [Fact]
    public void RefreshBackoff_DoublesCapsAndRespectsLongDelayThreshold()
    {
        Assert.Equal(30, RefreshBackoff.DelaySeconds(1));
        Assert.Equal(60, RefreshBackoff.DelaySeconds(2));
        Assert.Equal(120, RefreshBackoff.DelaySeconds(3));
        Assert.Equal(240, RefreshBackoff.DelaySeconds(4));
        Assert.Equal(300, RefreshBackoff.DelaySeconds(5));
        Assert.Equal(300, RefreshBackoff.DelaySeconds(8));
        Assert.Equal(3600, RefreshBackoff.DelaySeconds(9));
        Assert.Equal(120, RefreshBackoff.DelaySeconds(9, intervalSeconds: 120));
    }

    [Fact]
    public void ConnectionSettings_PreservesSavedKeyWhenOnlyUrlChanges()
    {
        var settings = new ConnectionSettings("https://proxy.example.com", NewApiKey: "", ApiKeyConfigured: true);
        Assert.True(settings.IsFormFilled);
        Assert.True(settings.CanSave);
        Assert.False(settings.ShowsKeychainNotice);
        Assert.True(ConnectionSettings.StartsCollapsed("https://proxy.example.com", true));

        var keyForTest = settings.ApiKeyForTesting(() => "saved-key");
        Assert.Equal("saved-key", keyForTest);

        var saveCalled = false;
        settings.SaveApiKeyIfNeeded(_ => saveCalled = true);
        Assert.False(saveCalled);
    }

    [Fact]
    public void ApiError_ClassifiesAuthAndRateLimit()
    {
        Assert.True(new ApiException(ApiErrorKind.HttpError, 401).IsAuthFailure);
        Assert.True(new ApiException(ApiErrorKind.HttpError, 403).IsAuthFailure);
        Assert.False(new ApiException(ApiErrorKind.HttpError, 500).IsAuthFailure);
        Assert.True(new ApiException(ApiErrorKind.HttpError, 429).IsRateLimited);
    }

    [Fact]
    public async Task ApiService_ResolvesLeastRemainingPersonalBudgetAndSkipsUserLimitForTeamKeys()
    {
        var handler = new MockHttpMessageHandler((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/key/info")
            {
                return Task.FromResult(MockHttpMessageHandler.JsonResponse("""
                {
                  "info": {
                    "team_id": "team-1",
                    "user_id": "user-1",
                    "spend": 20.0,
                    "max_budget": 100.0,
                    "budget_duration": "30d"
                  }
                }
                """));
            }

            if (path == "/team/team-1/members/me")
            {
                return Task.FromResult(MockHttpMessageHandler.JsonResponse("""
                {
                  "user_id": "user-1",
                  "spend": 45.0,
                  "litellm_budget_table": {
                    "max_budget": 50.0,
                    "budget_duration": "30d"
                  }
                }
                """));
            }

            if (path == "/team/info")
            {
                return Task.FromResult(MockHttpMessageHandler.JsonResponse("""
                {
                  "team_info": {
                    "spend": 100.0,
                    "max_budget": 101.0,
                    "budget_duration": "30d"
                  }
                }
                """));
            }

            if (path == "/v2/user/info")
            {
                // User limit has $0.50 remaining, but must be ignored because key belongs to a team
                return Task.FromResult(MockHttpMessageHandler.JsonResponse("""
                {
                  "user_id": "user-1",
                  "spend": 9.5,
                  "max_budget": 10.0,
                  "budget_duration": "30d"
                }
                """));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        using var client = new HttpClient(handler);
        using var api = new ApiService(client);
        var result = await api.FetchResolvedBudgetInfoAsync("https://proxy.example.com", "sk-test");

        Assert.Equal("/team/team-1/members/me", result.Endpoint);
        Assert.Equal(5.0, result.Info.RemainingBudget, 6);
        Assert.Null(result.SharedTeamBudget);
    }

    [Fact]
    public async Task ApiService_ToleratesUserInfoTimeoutForTeamKeyWithMemberSpend()
    {
        var handler = new MockHttpMessageHandler((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/key/info")
            {
                return Task.FromResult(MockHttpMessageHandler.JsonResponse("""{"info":{"team_id":"t1","user_id":"u1"}}"""));
            }

            if (path == "/team/t1/members/me")
            {
                return Task.FromResult(MockHttpMessageHandler.JsonResponse("""{"user_id":"u1","spend":14.25}"""));
            }

            if (path == "/team/info")
            {
                return Task.FromResult(MockHttpMessageHandler.JsonResponse("""{"team_info":{"spend":50,"max_budget":200}}"""));
            }

            if (path == "/v2/user/info")
            {
                throw new TimeoutException("Timed out");
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        using var client = new HttpClient(handler);
        using var api = new ApiService(client);
        var result = await api.FetchResolvedBudgetInfoAsync("https://proxy.example.com", "sk-test");

        Assert.Equal(14.25, result.Info.Spend, 6);
        Assert.False(result.Info.HasBudgetLimit);
        Assert.NotNull(result.SharedTeamBudget);
        Assert.Equal(200.0, result.SharedTeamBudget!.MaxBudget);
        Assert.Contains("/v2/user/info: unavailable", result.LimitSources);
    }

    [Fact]
    public async Task ApiService_TeamSourceTransportErrorFallsBackGracefully()
    {
        var handler = new MockHttpMessageHandler((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/key/info")
            {
                return Task.FromResult(MockHttpMessageHandler.JsonResponse("""{"info":{"team_id":"t1","user_id":"u1","spend":5,"max_budget":20}}"""));
            }

            if (path.StartsWith("/team/", StringComparison.Ordinal))
            {
                throw new HttpRequestException("Team endpoint unreachable");
            }

            if (path == "/v2/user/info")
            {
                return Task.FromResult(MockHttpMessageHandler.JsonResponse("""{"user_id":"u1","spend":5}"""));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        using var client = new HttpClient(handler);
        using var api = new ApiService(client);
        var result = await api.FetchResolvedBudgetInfoAsync("https://proxy.example.com", "sk-test");

        Assert.Equal("/key/info", result.Endpoint);
        Assert.Equal(15.0, result.Info.RemainingBudget, 6);
        Assert.Contains("unavailable", result.LimitSources);
    }
}
