using System.Net;
using System.Text.Json;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;
using LLMBudgetTracker.Core.ViewModels;
using Xunit;

namespace LLMBudgetTracker.Tests;

public sealed class ViewModelAndEdgeCaseTests
{
    [Fact]
    public void BudgetPeriod_ComputesPeriodStartAndSafeSpendLine()
    {
        var resetAt = new DateTimeOffset(2026, 5, 11, 0, 0, 0, TimeSpan.Zero);
        var info = new BudgetInfo("u1", Spend: 20.0, MaxBudget: 100.0, BudgetDuration: "10d", BudgetResetAt: resetAt, UserEmail: null);

        var start = BudgetPeriod.PeriodStart(info, TimeZoneInfo.Utc);
        Assert.NotNull(start);
        Assert.Equal("2026-05-01", DayKeyFormatter.FormatUtc(start!.Value));

        var now = new DateTimeOffset(2026, 5, 3, 12, 0, 0, TimeSpan.Zero);
        var dailySpend = new[]
        {
            new DailySpendAmount(new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero), 10.0),
            new DailySpendAmount(new DateTimeOffset(2026, 5, 2, 0, 0, 0, TimeSpan.Zero), 10.0)
        };

        var line = BudgetPeriod.SafeSpendLine(info, dailySpend, start, now, TimeZoneInfo.Utc);
        Assert.Equal(3, line.Count);
        Assert.Equal(10.0, line[0].Amount, 6); // 100 / 10
        Assert.Equal(10.0, line[1].Amount, 6); // 90 / 9
        Assert.Equal(10.0, line[2].Amount, 6); // 80 / 8
    }

    [Fact]
    public void DailyActivityEndDate_IncludesNewestOfUtcAndLocalDay()
    {
        var plus10 = TimeZoneInfo.CreateCustomTimeZone("UTC+10", TimeSpan.FromHours(10), "UTC+10", "UTC+10");
        var minus5 = TimeZoneInfo.CreateCustomTimeZone("UTC-5", TimeSpan.FromHours(-5), "UTC-5", "UTC-5");

        // 2026-04-15 20:00 UTC -> 2026-04-16 06:00 in UTC+10, 2026-04-15 15:00 in UTC-5
        var instant = new DateTimeOffset(2026, 4, 15, 20, 0, 0, TimeSpan.Zero);
        Assert.Equal("2026-04-16", DayKeyFormatter.FormatUtc(DailyActivityDateHelpers.DailyActivityEndDate(instant, plus10)));
        Assert.Equal("2026-04-15", DayKeyFormatter.FormatUtc(DailyActivityDateHelpers.DailyActivityEndDate(instant, minus5)));

        // 2026-04-16 02:00 UTC -> 2026-04-15 21:00 in UTC-5 (UTC is newer!)
        var earlyUtc = new DateTimeOffset(2026, 4, 16, 2, 0, 0, TimeSpan.Zero);
        Assert.Equal("2026-04-16", DayKeyFormatter.FormatUtc(DailyActivityDateHelpers.DailyActivityEndDate(earlyUtc, minus5)));
        Assert.Equal("2026-04-15", DayKeyFormatter.FormatUtc(DailyActivityDateHelpers.LocalCalendarDay(earlyUtc, minus5)));
    }

    [Fact]
    public void CachedActivityEnvelope_RejectsOldVersionsAndWrongUsers()
    {
        var day = new DailySpendData("2026-04-10", new SpendMetrics(Spend: 2.0));
        var oldVersion = new CachedActivityEnvelope(version: 3, userId: "u1", items: [day]);
        Assert.Null(oldVersion.ItemsForUser("u1"));

        var current = new CachedActivityEnvelope(userId: "u1", items: [day]);
        Assert.Single(current.ItemsForUser("u1")!);
        Assert.Single(current.ItemsForUser(null)!);
        Assert.Null(current.ItemsForUser("u2"));
    }

    [Fact]
    public void RequestLogger_PrunesOldAndCapsEntries()
    {
        var now = new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);
        var store = new InMemoryEncryptedStore();
        var logger = new RequestLogger(store, () => now);

        logger.Add(new ApiRequestLog(Guid.NewGuid(), now.AddHours(-25), "/old", "https://x/old", "GET", null, null, 200, "", null, []));
        logger.Add(new ApiRequestLog(Guid.NewGuid(), now.AddMinutes(-5), "/recent", "https://x/recent", "GET", null, null, 200, "{}", null, []));

        Assert.Single(logger.Logs);
        Assert.Equal("/recent", logger.Logs[0].Endpoint);

        logger.Clear();
        Assert.Empty(logger.Logs);
    }

    [Fact]
    public async Task BudgetViewModel_HandlesAuthRateLimitOfflineAndReset()
    {
        var now = new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);
        var settings = new InMemorySettingsStore();
        var secrets = new InMemorySecretStore();
        var encrypted = new InMemoryEncryptedStore();
        using var net = new FakeNetworkMonitor(connected: true);
        var lifecycle = new FakeLifecycleService();

        var nextStatus = HttpStatusCode.Unauthorized;
        var handler = new MockHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(nextStatus)));
        using var client = new HttpClient(handler);
        using var api = new ApiService(client, () => now);

        using var vm = new BudgetViewModel(
            settings,
            secrets,
            encrypted,
            net,
            lifecycle,
            api: api,
            now: () => now,
            startTimerImmediately: false);

        // Not configured initially
        await vm.RefreshAsync();
        Assert.Equal(AppLoadState.NotConfigured, vm.AppState);

        // Configure URL + key -> 401 auth error
        vm.EndpointUrl = "https://proxy.example.com";
        secrets.Save("sk-secret");
        await vm.RefreshAsync();
        Assert.Equal(AppLoadState.AuthError, vm.AppState);

        // 429 rate limit
        nextStatus = HttpStatusCode.TooManyRequests;
        await vm.RefreshAsync();
        Assert.Equal(AppLoadState.RateLimited, vm.AppState);

        // Temporary increase extracted fields
        var temp = new TemporaryBudgetIncrease(25.0, now.AddDays(2));
        var fields = BudgetViewModel.TemporaryIncreaseFields(new BudgetInfo("u1", 10, 125, "30d", null, null, temp));
        Assert.Equal("$25.00", fields.First(f => f.Name == "temp_budget_increase").Value);

        // Reset wipes secrets & calls relaunch
        vm.ResetToInitialState();
        Assert.False(secrets.IsConfigured);
        Assert.True(lifecycle.Relaunched);
    }

    [Fact]
    public async Task RequestLogger_ConcurrentAddAndSnapshot_IsThreadSafeAndCapsEntries()
    {
        var now = new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);
        var store = new InMemoryEncryptedStore();
        using var logger = new RequestLogger(store, () => now);

        var tasks = Enumerable.Range(0, 16).Select(worker => Task.Run(() =>
        {
            for (var i = 0; i < 15; i++)
            {
                logger.Add(new ApiRequestLog(
                    Guid.NewGuid(),
                    now.AddSeconds(-i),
                    $"/w{worker}/{i}",
                    $"https://x/w{worker}/{i}",
                    "GET",
                    null,
                    null,
                    200,
                    "{}",
                    null,
                    []));
                _ = logger.GetSnapshot();
            }
        }));

        await Task.WhenAll(tasks);

        var snapshot = logger.GetSnapshot();
        Assert.Equal(100, snapshot.Count);
    }

    [Fact]
    public async Task ViewModels_ConcurrentRefreshAndUpdateCheck_ExecuteSingleFlight()
    {
        var now = new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);
        var settings = new InMemorySettingsStore();
        var secrets = new InMemorySecretStore();
        secrets.Save("sk-secret");
        var encrypted = new InMemoryEncryptedStore();
        using var net = new FakeNetworkMonitor(connected: true);
        var lifecycle = new FakeLifecycleService();

        var budgetCalls = 0;
        var budgetGate = new TaskCompletionSource();
        var handler = new MockHttpMessageHandler(async (req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/key/info", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref budgetCalls);
                await budgetGate.Task;
                return MockHttpMessageHandler.JsonResponse("""{"info":{"spend":10,"max_budget":100}}""");
            }

            return MockHttpMessageHandler.JsonResponse("""{"user_id":"u1","spend":10,"max_budget":100}""");
        });
        using var client = new HttpClient(handler);
        using var api = new ApiService(client, () => now);
        using var budgetVm = new BudgetViewModel(settings, secrets, encrypted, net, lifecycle, api: api, now: () => now, startTimerImmediately: false)
        {
            EndpointUrl = "https://proxy.example.com"
        };

        var t1 = budgetVm.RefreshAsync();
        var t2 = budgetVm.RefreshAsync();
        var t3 = budgetVm.RefreshAsync();
        budgetGate.SetResult();
        await Task.WhenAll(t1, t2, t3);
        Assert.Equal(1, budgetCalls);

        // Antigravity single-flight
        var agGate = new TaskCompletionSource();
        var cli = new FakeAntigravityCliClient
        {
            UsageHandler = async (_, _) =>
            {
                await agGate.Task;
                var snap = new AntigravityUsageSnapshot(now, "", [], "Gemini Neon (High)");
                return new AntigravityCliUsageResult(snap, "{}", @"C:\tools\agy.exe");
            }
        };
        var agVm = new AntigravityViewModel(settings, encrypted, cli, budgetVm.DevMode, budgetVm.RequestLogger, now: () => now)
        {
            IsEnabled = true
        };
        var a1 = agVm.RefreshAsync();
        var a2 = agVm.RefreshAsync();
        agGate.SetResult();
        await Task.WhenAll(a1, a2);
        Assert.Equal(1, cli.UsageCalls);

        // UpdateViewModel single-flight
        var updGate = new TaskCompletionSource();
        var checker = new FakeUpdateChecker
        {
            Handler = async _ =>
            {
                await updGate.Task;
                return new ReleaseInfo("v0.3.0", now.AddHours(-1));
            }
        };
        using var updVm = new UpdateViewModel(settings, checker: checker, currentVersion: "0.2.3", now: () => now);
        var u1 = updVm.CheckNowAsync();
        var u2 = updVm.CheckNowAsync();
        updGate.SetResult();
        await Task.WhenAll(u1, u2);
        Assert.Equal(1, checker.CallCount);
    }
}
