using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using LLMBudgetTracker.App.Services;
using LLMBudgetTracker.App.Views;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;
using LLMBudgetTracker.Core.ViewModels;
using MenuItem = System.Windows.Controls.MenuItem;
using Xunit;

namespace LLMBudgetTracker.App.Tests;

public sealed class WindowsServicesTests
{
    private static string CreateTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "LLMBudgetTracker_Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public void JsonSettingsStore_DebouncesFlushesReloadsAndRecoversFromCorruption()
    {
        var dir = CreateTempDir();
        try
        {
            using (var store = new JsonSettingsStore(dir, saveDebounce: TimeSpan.FromMilliseconds(50)))
            {
                store.SetString("k.str", "hello");
                store.SetInt("k.int", 42);
                store.SetDouble("k.dbl", 3.14);
                store.SetBool("k.bool", true);
                var now = new DateTimeOffset(2026, 12, 26, 1, 0, 0, TimeSpan.Zero);
                store.SetDateTimeOffset("k.dto", now);
                store.Flush();
            }

            using (var reloaded = new JsonSettingsStore(dir, saveDebounce: TimeSpan.Zero))
            {
                Assert.Equal("hello", reloaded.GetString("k.str"));
                Assert.Equal(42, reloaded.GetInt("k.int"));
                Assert.Equal(3.14, reloaded.GetDouble("k.dbl")!.Value, 6);
                Assert.True(reloaded.GetBool("k.bool"));
                Assert.Equal(new DateTimeOffset(2026, 12, 26, 1, 0, 0, TimeSpan.Zero), reloaded.GetDateTimeOffset("k.dto"));

                reloaded.Remove("k.str");
                Assert.Null(reloaded.GetString("k.str"));
            }

            // Corrupt JSON must recover cleanly to an empty store
            File.WriteAllText(Path.Combine(dir, "settings.json"), "{not-valid-json");
            using (var recovered = new JsonSettingsStore(dir, saveDebounce: TimeSpan.Zero))
            {
                Assert.Null(recovered.GetString("k.int"));
                recovered.SetString("k.fresh", "ok");
            }

            using (var verify = new JsonSettingsStore(dir, saveDebounce: TimeSpan.Zero))
            {
                Assert.Equal("ok", verify.GetString("k.fresh"));
                verify.RemoveAll();
            }

            Assert.False(File.Exists(Path.Combine(dir, "settings.json")));
        }
        finally
        {
            TryDeleteDir(dir);
        }
    }

    [Fact]
    public void CredentialManagerStore_RoundTripsAndDeletesIsolatedTarget()
    {
        var target = $"LLMBudgetTracker/test-secret-{Guid.NewGuid():N}";
        var store = new CredentialManagerStore(target);
        try
        {
            Assert.False(store.IsConfigured);
            Assert.Throws<SecretStoreException>(() => store.Load());

            store.Save("sk-test-secret-12345");
            Assert.True(store.IsConfigured);
            Assert.Equal("sk-test-secret-12345", store.Load());

            store.Save("sk-updated-secret-99999");
            Assert.Equal("sk-updated-secret-99999", store.Load());

            store.Delete();
            Assert.False(store.IsConfigured);
        }
        finally
        {
            CredentialManagerStore.DeleteTarget(target);
        }
    }

    [Fact]
    public void AesGcmEncryptedStore_RoundTripsDetectsTamperingAndCrossKeySwapAndMigratesLegacyBlobs()
    {
        var dir = CreateTempDir();
        var keyTarget = $"LLMBudgetTracker/test-aes-key-{Guid.NewGuid():N}";
        var store = new AesGcmEncryptedStore(dir, keyTarget);

        try
        {
            var payload = Encoding.UTF8.GetBytes("""{"spend":42.5,"user":"tester"}""");
            store.Set(payload, "key-a");
            var decrypted = store.GetData("key-a");
            Assert.NotNull(decrypted);
            Assert.Equal(payload, decrypted);

            // Tampering with ciphertext must throw DecryptionFailed
            var storeDir = Path.Combine(dir, "store");
            var keyAFile = Path.Combine(
                storeDir,
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("key-a"))).ToLowerInvariant() + ".enc");
            var keyBFile = Path.Combine(
                storeDir,
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("key-b"))).ToLowerInvariant() + ".enc");

            // Copying key-a's encrypted file to key-b's filename must fail AAD verification
            File.Copy(keyAFile, keyBFile, overwrite: true);
            var swapEx = Assert.Throws<EncryptedStoreException>(() => store.GetData("key-b"));
            Assert.Equal(EncryptedStoreErrorCode.DecryptionFailed, swapEx.Code);

            // Flip a byte in key-a's ciphertext
            var bytes = File.ReadAllBytes(keyAFile);
            bytes[^1] ^= 0xFF;
            File.WriteAllBytes(keyAFile, bytes);
            var tamperEx = Assert.Throws<EncryptedStoreException>(() => store.GetData("key-a"));
            Assert.Equal(EncryptedStoreErrorCode.DecryptionFailed, tamperEx.Code);

            // Legacy blob without AAD must decrypt cleanly and auto-migrate to AAD-bound ciphertext
            var symKey = CredentialManagerStore.ReadBytes(keyTarget)!;
            var nonce = RandomNumberGenerator.GetBytes(12);
            var cipher = new byte[payload.Length];
            var tag = new byte[16];
            using (var aes = new AesGcm(symKey, 16))
            {
                aes.Encrypt(nonce, payload, cipher, tag);
            }

            var legacyBlob = new byte[12 + 16 + cipher.Length];
            Buffer.BlockCopy(nonce, 0, legacyBlob, 0, 12);
            Buffer.BlockCopy(tag, 0, legacyBlob, 12, 16);
            Buffer.BlockCopy(cipher, 0, legacyBlob, 28, cipher.Length);
            File.WriteAllBytes(keyAFile, legacyBlob);

            var migrated = store.GetData("key-a");
            Assert.Equal(payload, migrated);

            // After migration, copying key-a to key-b must fail AAD check
            File.Copy(keyAFile, keyBFile, overwrite: true);
            Assert.Throws<EncryptedStoreException>(() => store.GetData("key-b"));

            store.ClearAllAndDeleteKey();
            Assert.False(Directory.Exists(storeDir));
            Assert.Null(CredentialManagerStore.ReadBytes(keyTarget));
        }
        finally
        {
            store.ClearAllAndDeleteKey();
            TryDeleteDir(dir);
        }
    }

    [Fact]
    public async Task WindowsUpdateInstaller_RejectsChecksumMismatchAndUntrustedRedirectsAndMatchesArch()
    {
        Assert.True(WindowsUpdateInstaller.IsMatchingInstallerForArchitecture("LLMBudgetTracker-Setup-0.2.9.exe", Architecture.X64));
        Assert.False(WindowsUpdateInstaller.IsMatchingInstallerForArchitecture("LLMBudgetTracker-ARM64-Setup-0.2.9.exe", Architecture.X64));
        Assert.False(WindowsUpdateInstaller.IsMatchingInstallerForArchitecture("LLMBudgetTracker-Setup-0.2.8-arm64.exe", Architecture.X64));
        Assert.True(WindowsUpdateInstaller.IsMatchingInstallerForArchitecture("LLMBudgetTracker-ARM64-Setup-0.2.9.exe", Architecture.Arm64));
        Assert.True(WindowsUpdateInstaller.IsMatchingInstallerForArchitecture("LLMBudgetTracker-Setup-0.2.8-arm64.exe", Architecture.Arm64));
        Assert.False(WindowsUpdateInstaller.IsMatchingInstallerForArchitecture("LLMBudgetTracker-Setup-0.2.9.exe", Architecture.Arm64));

        var dir = CreateTempDir();
        try
        {
            var archAsset = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? "LLMBudgetTracker-ARM64-Setup-0.2.9.exe"
                : "LLMBudgetTracker-Setup-0.2.9.exe";

            var lifecycle = new DummyLifecycleService();

            // 1. Tampered installer fails SHA-256 verification and deletes .part file
            var mismatchHandler = new StubHttpHandler((req, _) =>
            {
                if (req.RequestUri!.AbsoluteUri.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
                {
                    var expectedHash = new string('a', 64);
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent($"{expectedHash}  {archAsset}\n", Encoding.UTF8)
                    });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Encoding.UTF8.GetBytes("corrupted-installer-bytes"))
                });
            });

            using (var http = new HttpClient(mismatchHandler))
            using (var installer = new WindowsUpdateInstaller(lifecycle, httpClient: http, updatesDirectory: dir))
            {
                var update = new AvailableUpdate(
                    Version: "0.2.8",
                    CurrentVersion: "0.2.7",
                    ReleasePageUrl: "https://github.com/slPerryRhodan/llm-budget-tracker-win-native/releases/tag/v0.2.8",
                    InstallerAssetName: archAsset,
                    InstallerDownloadUrl: $"https://github.com/slPerryRhodan/llm-budget-tracker-win-native/releases/download/v0.2.8/{archAsset}",
                    ChecksumsDownloadUrl: "https://github.com/slPerryRhodan/llm-budget-tracker-win-native/releases/download/v0.2.8/SHA256SUMS.txt");

                var result = await installer.InstallUpdateAsync(update);
                Assert.Equal(UpdateInstallOutcome.Failed, result.Outcome);
                Assert.Contains("SHA-256", result.Message);
                Assert.False(lifecycle.ShutDown);
                Assert.Empty(Directory.GetFiles(dir));
            }

            // 2. Untrusted redirect host is blocked before download
            var untrustedRedirectHandler = new StubHttpHandler((_, _) =>
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://evil.example.com/SHA256SUMS.txt");
                return Task.FromResult(redirect);
            });

            using (var http = new HttpClient(untrustedRedirectHandler))
            using (var installer = new WindowsUpdateInstaller(lifecycle, httpClient: http, updatesDirectory: dir))
            {
                var update = new AvailableUpdate(
                    Version: "0.2.8",
                    CurrentVersion: "0.2.7",
                    ReleasePageUrl: "https://github.com/slPerryRhodan/llm-budget-tracker-win-native/releases/tag/v0.2.8",
                    InstallerAssetName: archAsset,
                    InstallerDownloadUrl: $"https://github.com/slPerryRhodan/llm-budget-tracker-win-native/releases/download/v0.2.8/{archAsset}",
                    ChecksumsDownloadUrl: "https://github.com/slPerryRhodan/llm-budget-tracker-win-native/releases/download/v0.2.8/SHA256SUMS.txt");

                var result = await installer.InstallUpdateAsync(update);
                Assert.Equal(UpdateInstallOutcome.Failed, result.Outcome);
                Assert.Contains("untrusted", result.Message, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            TryDeleteDir(dir);
        }
    }

    [Fact]
    public void CrashLogger_SanitizesSecretsAndRotatesLargeLog()
    {
        var dir = CreateTempDir();
        try
        {
            var logPath = Path.Combine(dir, "crash.log");
            var ex = new InvalidOperationException("Auth failed for alice@example.com with sk-supersecretkey12345");
            CrashLogger.Log("UnitTest", ex, logPath);

            var content = File.ReadAllText(logPath, Encoding.UTF8);
            Assert.Contains("[UnitTest]", content);
            Assert.DoesNotContain("alice@example.com", content);
            Assert.DoesNotContain("sk-supersecretkey12345", content);
            Assert.Contains("[REDACTED_EMAIL]", content);
            Assert.Contains("[REDACTED_SECRET]", content);

            // Exceed 256 KB rotation threshold
            File.WriteAllText(logPath, new string('x', 300 * 1024));
            CrashLogger.Log("RotationTest", new Exception("rotated"), logPath);

            Assert.True(File.Exists(logPath + ".old"));
            Assert.Contains("RotationTest", File.ReadAllText(logPath, Encoding.UTF8));
        }
        finally
        {
            TryDeleteDir(dir);
        }
    }

    [Fact]
    public void AppContextMenuFactory_CreatesExpectedUnifiedItemsAndCheckStates()
    {
        Exception? threadError = null;
        var thread = new Thread(() =>
        {
            try
            {
                var dir = CreateTempDir();
                try
                {
                    using var settings = new JsonSettingsStore(Path.Combine(dir, "settings.json"));
                    var secrets = new StubSecretStore();
                    var encrypted = new StubEncryptedStore();
                    var net = new StubNetworkMonitor();
                    var lifecycle = new DummyLifecycleService();

                    using var vm = new BudgetViewModel(
                        settings,
                        secrets,
                        encrypted,
                        net,
                        lifecycle,
                        startTimerImmediately: false);

                    vm.FloatingWidgetEnabled = true;
                    vm.FloatingWidgetDockedToTaskbar = true;

                    var menu = AppContextMenuFactory.Create(
                        vm,
                        openOverview: () => { },
                        openDashboard: () => { },
                        refreshNow: () => { },
                        openSettings: () => { },
                        quitApp: () => { });

                    var items = menu.Items.OfType<MenuItem>().ToList();
                    var headers = items.Select(i => i.Header?.ToString() ?? string.Empty).ToArray();
                    Assert.Equal(
                        [
                            "Open Overview",
                            "Open Dashboard",
                            "Show Progress Bar Widget",
                            "Dock Widget to Taskbar",
                            "Refresh Now",
                            "Settings...",
                            "Quit App"
                        ],
                        headers);

                    var showItem = items[2];
                    var dockItem = items[3];
                    Assert.True(showItem.IsCheckable);
                    Assert.True(showItem.IsChecked);
                    Assert.True(dockItem.IsCheckable);
                    Assert.True(dockItem.IsChecked);
                }
                finally
                {
                    TryDeleteDir(dir);
                }
            }
            catch (Exception ex)
            {
                threadError = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(threadError);
    }

    [Fact]
    public void TaskbarDockController_ExcludesWindowsShellPopupsFromFullscreenDetection()
    {
        Assert.True(TaskbarDockController.IsShellWindowClass("Shell_TrayWnd"));
        Assert.True(TaskbarDockController.IsShellWindowClass("Shell_SecondaryTrayWnd"));
        Assert.True(TaskbarDockController.IsShellWindowClass("XamlExplorerHostIslandWindow"));
        Assert.True(TaskbarDockController.IsShellWindowClass("TopLevelWindowForOverflowXamlIsland"));
        Assert.True(TaskbarDockController.IsShellWindowClass("Xaml_WindowedPopupClass"));
        Assert.True(TaskbarDockController.IsShellWindowClass("#32768"));
        Assert.False(TaskbarDockController.IsShellWindowClass("Chrome_WidgetWin_1"));

        Assert.True(TaskbarDockController.IsShellProcessName("explorer"));
        Assert.True(TaskbarDockController.IsShellProcessName("ShellExperienceHost"));
        Assert.True(TaskbarDockController.IsShellProcessName("StartMenuExperienceHost"));
        Assert.False(TaskbarDockController.IsShellProcessName("vlc"));
        Assert.False(TaskbarDockController.IsShellProcessName(null));
    }

    [Fact]
    public void WindowBoundsPersistence_StoresFloatingSizesIndependentlyPerLayoutAndClampsTo680()
    {
        var dir = CreateTempDir();
        try
        {
            using var store = new JsonSettingsStore(dir, saveDebounce: TimeSpan.Zero);

            Assert.Equal((null, null), WindowBoundsPersistence.LoadFloatingWidgetSize(store, FloatingWidgetLayoutMode.VerticalStack));
            Assert.Equal((null, null), WindowBoundsPersistence.LoadFloatingWidgetSize(store, FloatingWidgetLayoutMode.HorizontalStrip));

            WindowBoundsPersistence.SaveFloatingWidgetSize(130, 74, store, FloatingWidgetLayoutMode.VerticalStack);
            WindowBoundsPersistence.SaveFloatingWidgetSize(520, 30, store, FloatingWidgetLayoutMode.HorizontalStrip);

            Assert.Equal((130.0, 74.0), WindowBoundsPersistence.LoadFloatingWidgetSize(store, FloatingWidgetLayoutMode.VerticalStack));
            Assert.Equal((520.0, 30.0), WindowBoundsPersistence.LoadFloatingWidgetSize(store, FloatingWidgetLayoutMode.HorizontalStrip));

            // Out-of-range dimensions clamp to allowed bounds (including raised 680px max width)
            WindowBoundsPersistence.SaveFloatingWidgetSize(999, 5, store, FloatingWidgetLayoutMode.HorizontalStrip);
            Assert.Equal(
                (WindowBoundsPersistence.MaxFloatingWidgetWidth, WindowBoundsPersistence.MinFloatingWidgetHeight),
                WindowBoundsPersistence.LoadFloatingWidgetSize(store, FloatingWidgetLayoutMode.HorizontalStrip));
            Assert.Equal(680.0, WindowBoundsPersistence.MaxFloatingWidgetWidth);
        }
        finally
        {
            TryDeleteDir(dir);
        }
    }

    [Fact]
    public void WidgetLayoutFactory_ResolvesFloatingAndDockedRenderers()
    {
        Assert.IsType<VerticalStackWidgetLayout>(WidgetLayoutFactory.Resolve(
            isDocked: false,
            TaskbarWidgetLayoutMode.HorizontalStrip,
            FloatingWidgetLayoutMode.VerticalStack));

        Assert.IsType<HorizontalStripWidgetLayout>(WidgetLayoutFactory.Resolve(
            isDocked: false,
            TaskbarWidgetLayoutMode.CompactStack,
            FloatingWidgetLayoutMode.HorizontalStrip));

        Assert.IsType<CompactStackWidgetLayout>(WidgetLayoutFactory.Resolve(
            isDocked: true,
            TaskbarWidgetLayoutMode.CompactStack,
            FloatingWidgetLayoutMode.VerticalStack));

        Assert.IsType<HorizontalStripWidgetLayout>(WidgetLayoutFactory.Resolve(
            isDocked: true,
            TaskbarWidgetLayoutMode.HorizontalStrip,
            FloatingWidgetLayoutMode.VerticalStack));
    }

    private sealed class StubSecretStore : ISecretStore
    {
        public bool IsConfigured => false;
        public string Load() => string.Empty;
        public void Save(string value) { }
        public void Delete() { }
    }

    private sealed class StubEncryptedStore : IEncryptedStore
    {
        public void Set(byte[] data, string key) { }
        public byte[]? GetData(string key) => null;
        public void Remove(string key) { }
    }

    private sealed class StubNetworkMonitor : INetworkMonitor
    {
        public bool IsConnected => true;
        public event Action? BecameReachable { add { } remove { } }
        public event Action? BecameUnreachable { add { } remove { } }
        public void Dispose() { }
    }

    private sealed class DummyLifecycleService : IAppLifecycleService
    {
        public bool ShutDown { get; private set; }
        public void Relaunch() { }
        public void Shutdown() => ShutDown = true;
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }
}
