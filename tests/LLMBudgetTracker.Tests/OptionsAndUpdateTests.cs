using System.Text;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;
using LLMBudgetTracker.Core.ViewModels;
using Xunit;

namespace LLMBudgetTracker.Tests;

public sealed class OptionsAndUpdateTests
{
    [Fact]
    public void MenuBarIconStyle_AndLinePosition_RoundTripStorage()
    {
        var store = new InMemorySettingsStore();
        Assert.Equal(MenuBarIconStyle.Bar, MenuBarIconStyleExtensions.Load(store));
        Assert.Equal(MenuBarLinePosition.Below, MenuBarLinePositionExtensions.Load(store));

        MenuBarIconStyle.Ring.Save(store);
        MenuBarLinePosition.Above.Save(store);

        Assert.Equal(MenuBarIconStyle.Ring, MenuBarIconStyleExtensions.Load(store));
        Assert.Equal(MenuBarLinePosition.Above, MenuBarLinePositionExtensions.Load(store));
    }

    [Fact]
    public void UpdatePolicy_DetectsNewReleaseImmediatelyAndValidatesHashesAndHosts()
    {
        var now = new DateTimeOffset(2026, 12, 25, 18, 0, 0, TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromHours(1), UpdatePolicy.CheckInterval);
        Assert.Equal(TimeSpan.Zero, UpdatePolicy.MinimumReleaseAge);

        var freshRelease = new ReleaseInfo(
            Version: "v0.2.2",
            PublishedAt: now.AddSeconds(-30),
            ReleasePageUrl: "https://github.com/slPerryRhodan/llm-budget-tracker-win-native/releases/tag/v0.2.2",
            InstallerAssetName: "LLMBudgetTracker-Setup-0.2.2.exe",
            InstallerDownloadUrl: "https://github.com/slPerryRhodan/llm-budget-tracker-win-native/releases/download/v0.2.2/LLMBudgetTracker-Setup-0.2.2.exe",
            ChecksumsDownloadUrl: "https://github.com/slPerryRhodan/llm-budget-tracker-win-native/releases/download/v0.2.2/SHA256SUMS.txt");

        // Freshly published releases are detected immediately (no 12h wait)
        var available = UpdatePolicy.AvailableUpdate("0.2.1", freshRelease, dismissedVersion: null, now);
        Assert.NotNull(available);
        Assert.Equal("0.2.2", available!.Version);
        Assert.True(available.CanAutoInstall);

        // Dismissed or same/older versions are ignored
        Assert.Null(UpdatePolicy.AvailableUpdate("0.2.1", freshRelease, dismissedVersion: "0.2.2", now));
        Assert.Null(UpdatePolicy.AvailableUpdate("0.2.2", freshRelease, dismissedVersion: null, now));

        // Trusted download URL validation
        Assert.True(UpdatePolicy.IsTrustedReleaseDownloadUrl("https://github.com/owner/repo/releases/download/v0.2.2/app.exe"));
        Assert.True(UpdatePolicy.IsTrustedReleaseDownloadUrl("https://objects.githubusercontent.com/github-production-release-asset/123"));
        Assert.True(UpdatePolicy.IsTrustedReleaseDownloadUrl("https://release-assets.githubusercontent.com/123"));
        Assert.False(UpdatePolicy.IsTrustedReleaseDownloadUrl("http://github.com/owner/repo/app.exe"));
        Assert.False(UpdatePolicy.IsTrustedReleaseDownloadUrl("https://evil.example.com/app.exe"));

        // SHA256SUMS.txt parsing
        const string sums = """
            aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  LLMBudgetTracker-0.2.2-win-x64-portable.zip
            0123456789ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef  LLMBudgetTracker-Setup-0.2.2.exe
            """;
        Assert.Equal(
            "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
            UpdatePolicy.FindExpectedSha256(sums, "LLMBudgetTracker-Setup-0.2.2.exe"));
        Assert.Null(UpdatePolicy.FindExpectedSha256(sums, "missing.exe"));
    }

    [Fact]
    public void UpdateChecker_DecodesReleaseAssetsAndFiltersUntrustedUrls()
    {
        const string json = """
        {
          "tag_name": "v0.2.2",
          "published_at": "2026-12-25T17:00:00Z",
          "html_url": "https://github.com/slPerryRhodan/llm-budget-tracker-win-native/releases/tag/v0.2.2",
          "assets": [
            {
              "name": "LLMBudgetTracker-Setup-0.2.2.exe",
              "browser_download_url": "https://github.com/slPerryRhodan/llm-budget-tracker-win-native/releases/download/v0.2.2/LLMBudgetTracker-Setup-0.2.2.exe"
            },
            {
              "name": "SHA256SUMS.txt",
              "browser_download_url": "https://github.com/slPerryRhodan/llm-budget-tracker-win-native/releases/download/v0.2.2/SHA256SUMS.txt"
            }
          ]
        }
        """;

        var info = UpdateChecker.DecodeRelease(Encoding.UTF8.GetBytes(json), System.Runtime.InteropServices.Architecture.X64);
        Assert.Equal("v0.2.2", info.Version);
        Assert.Equal("LLMBudgetTracker-Setup-0.2.2.exe", info.InstallerAssetName);
        Assert.NotNull(info.InstallerDownloadUrl);
        Assert.NotNull(info.ChecksumsDownloadUrl);

        // ARM64 installer uses distinct LLMBudgetTracker-ARM64-Setup- prefix so legacy v0.2.2 x64 updaters
        // (which match the first LLMBudgetTracker-Setup-*.exe alphabetically) never pick ARM64 by mistake.
        const string multiArchJson = """
        {
          "tag_name": "v0.2.9",
          "published_at": "2026-12-26T00:00:00Z",
          "html_url": "https://github.com/slPerryRhodan/llm-budget-tracker-win-native/releases/tag/v0.2.9",
          "assets": [
            {
              "name": "LLMBudgetTracker-ARM64-Setup-0.2.9.exe",
              "browser_download_url": "https://github.com/slPerryRhodan/llm-budget-tracker-win-native/releases/download/v0.2.9/LLMBudgetTracker-ARM64-Setup-0.2.9.exe"
            },
            {
              "name": "LLMBudgetTracker-Setup-0.2.9.exe",
              "browser_download_url": "https://github.com/slPerryRhodan/llm-budget-tracker-win-native/releases/download/v0.2.9/LLMBudgetTracker-Setup-0.2.9.exe"
            },
            {
              "name": "SHA256SUMS.txt",
              "browser_download_url": "https://github.com/slPerryRhodan/llm-budget-tracker-win-native/releases/download/v0.2.9/SHA256SUMS.txt"
            }
          ]
        }
        """;
        var x64Info = UpdateChecker.DecodeRelease(Encoding.UTF8.GetBytes(multiArchJson), System.Runtime.InteropServices.Architecture.X64);
        var arm64Info = UpdateChecker.DecodeRelease(Encoding.UTF8.GetBytes(multiArchJson), System.Runtime.InteropServices.Architecture.Arm64);
        Assert.Equal("LLMBudgetTracker-Setup-0.2.9.exe", x64Info.InstallerAssetName);
        Assert.Equal("LLMBudgetTracker-ARM64-Setup-0.2.9.exe", arm64Info.InstallerAssetName);

        // Untrusted HTTP asset URL must be stripped
        const string badJson = """
        {
          "tag_name": "v0.2.2",
          "published_at": "2026-12-25T17:00:00Z",
          "html_url": "http://evil.example.com/release",
          "assets": [
            {
              "name": "LLMBudgetTracker-Setup-0.2.2.exe",
              "browser_download_url": "http://evil.example.com/setup.exe"
            }
          ]
        }
        """;
        var badInfo = UpdateChecker.DecodeRelease(Encoding.UTF8.GetBytes(badJson));
        Assert.Null(badInfo.ReleasePageUrl);
        Assert.Null(badInfo.InstallerDownloadUrl);
        Assert.Null(badInfo.InstallerAssetName);
    }

    [Fact]
    public async Task UpdateChecker_FollowsTrustedRedirectsAndBlocksUntrustedRedirectHosts()
    {
        const string validJson = """{"tag_name":"v0.2.6","published_at":"2026-12-26T00:00:00Z"}""";

        var trustedHandler = new MockHttpMessageHandler((req, _) =>
        {
            if (req.RequestUri!.AbsoluteUri.EndsWith("/latest", StringComparison.Ordinal))
            {
                var redirect = new HttpResponseMessage(System.Net.HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://api.github.com/repos/slPerryRhodan/llm-budget-tracker-win-native/releases/123");
                return Task.FromResult(redirect);
            }

            return Task.FromResult(MockHttpMessageHandler.JsonResponse(validJson));
        });
        using var trustedClient = new HttpClient(trustedHandler);
        using var trustedChecker = new UpdateChecker(httpClient: trustedClient);
        var release = await trustedChecker.FetchLatestReleaseAsync();
        Assert.Equal("v0.2.6", release.Version);
        Assert.Equal(2, trustedHandler.RequestedUris.Count);

        var untrustedHandler = new MockHttpMessageHandler((_, _) =>
        {
            var redirect = new HttpResponseMessage(System.Net.HttpStatusCode.Found);
            redirect.Headers.Location = new Uri("https://evil.example.com/release.json");
            return Task.FromResult(redirect);
        });
        using var untrustedClient = new HttpClient(untrustedHandler);
        using var untrustedChecker = new UpdateChecker(httpClient: untrustedClient);
        var ex = await Assert.ThrowsAsync<UpdateCheckException>(() => untrustedChecker.FetchLatestReleaseAsync());
        Assert.Equal(UpdateCheckErrorCode.InvalidUrl, ex.Code);
    }

    [Fact]
    public async Task UpdateViewModel_CheckNowIgnoresThrottleInstallsAndDismisses()
    {
        var now = new DateTimeOffset(2026, 12, 25, 18, 0, 0, TimeSpan.Zero);
        var settings = new InMemorySettingsStore();
        var installer = new FakeUpdateInstaller();
        var checker = new FakeUpdateChecker
        {
            Handler = _ => Task.FromResult(new ReleaseInfo(
                Version: "v0.2.2",
                PublishedAt: now.AddMinutes(-1),
                ReleasePageUrl: "https://github.com/slPerryRhodan/llm-budget-tracker-win-native/releases/tag/v0.2.2",
                InstallerAssetName: "LLMBudgetTracker-Setup-0.2.2.exe",
                InstallerDownloadUrl: "https://github.com/slPerryRhodan/llm-budget-tracker-win-native/releases/download/v0.2.2/LLMBudgetTracker-Setup-0.2.2.exe",
                ChecksumsDownloadUrl: "https://github.com/slPerryRhodan/llm-budget-tracker-win-native/releases/download/v0.2.2/SHA256SUMS.txt"))
        };

        using var vm = new UpdateViewModel(settings, checker, currentVersion: "0.2.1", now: () => now, installer: installer);
        await vm.CheckIfDueAsync(now);

        Assert.Equal(1, checker.CallCount);
        Assert.NotNull(vm.AvailableUpdate);
        Assert.Equal("0.2.2", vm.AvailableUpdate!.Version);
        Assert.True(vm.AvailableUpdate.CanAutoInstall);

        // Dismiss hides the banner, but explicit CheckNowAsync bypasses throttle & restores it
        vm.Dismiss();
        Assert.Null(vm.AvailableUpdate);

        await vm.CheckIfDueAsync(now.AddMinutes(5));
        Assert.Equal(1, checker.CallCount); // Still throttled for background check

        await vm.CheckNowAsync();
        Assert.Equal(2, checker.CallCount); // Manual check runs immediately
        Assert.NotNull(vm.AvailableUpdate);

        // Install triggers IUpdateInstaller with the resolved update metadata
        var installResult = await vm.InstallUpdateAsync();
        Assert.Equal(UpdateInstallOutcome.InstallerLaunched, installResult.Outcome);
        Assert.Single(installer.Calls);
        Assert.Equal("0.2.2", installer.Calls[0].Version);
        Assert.False(vm.IsInstalling);
    }

    [Fact]
    public async Task BudgetViewModel_DevModeInjectsSyntheticBudgetAndActivity()
    {
        var settings = new InMemorySettingsStore();
        var secrets = new InMemorySecretStore();
        var encrypted = new InMemoryEncryptedStore();
        using var net = new FakeNetworkMonitor(connected: true);
        var lifecycle = new FakeLifecycleService();

        using var vm = new BudgetViewModel(
            settings,
            secrets,
            encrypted,
            net,
            lifecycle,
            startTimerImmediately: false);

        vm.DevMode.IsEnabled = true;
        vm.DevMode.Spend = 45.50;
        vm.DevMode.MaxBudget = 100.0;
        vm.DailyActivityEnabled = true;

        await vm.RefreshAsync();

        Assert.Equal(AppLoadState.Loaded, vm.AppState);
        Assert.NotNull(vm.BudgetInfo);
        Assert.Equal(45.50, vm.BudgetInfo!.Spend, 6);
        Assert.True(vm.DailyActivity.Count >= 28);
        Assert.NotEmpty(vm.AvailableModelGroups);
    }
}
