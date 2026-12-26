using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;
using LLMBudgetTracker.Core.ViewModels;

namespace LLMBudgetTracker.App.Services;

/// <summary>
/// Downloads the signed/checksummed Inno Setup installer from GitHub Releases on user action,
/// verifies its SHA-256 digest against SHA256SUMS.txt, launches it silently with auto-relaunch,
/// and shuts down the current instance so files can be updated in place.
/// </summary>
public sealed class WindowsUpdateInstaller : IUpdateInstaller, IDisposable
{
    private const int MaxRedirects = 5;
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(5);

    private readonly IAppLifecycleService _lifecycle;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;
    private readonly string _updatesDirectory;

    public WindowsUpdateInstaller(
        IAppLifecycleService lifecycle,
        HttpClient? httpClient = null,
        string? updatesDirectory = null)
    {
        _lifecycle = lifecycle;
        _updatesDirectory = updatesDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LLMBudgetTracker",
            "updates");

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
                AllowAutoRedirect = false // Validate every redirect target against TrustedReleaseHosts
            };
            _httpClient = new HttpClient(handler)
            {
                Timeout = DownloadTimeout
            };
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd($"LLMBudgetTracker/{UpdateChecker.AppVersion}");
            _ownsClient = true;
        }
    }

    public static bool IsMatchingInstallerForArchitecture(string? assetName, Architecture architecture) =>
        !string.IsNullOrWhiteSpace(assetName) &&
        UpdateChecker.IsInstallerAssetForArchitecture(assetName.Trim(), architecture);

    public async Task<UpdateInstallResult> InstallUpdateAsync(
        AvailableUpdate update,
        Action<double?, string>? reportProgress = null,
        CancellationToken cancellationToken = default)
    {
        var canUseInstaller =
            update.CanAutoInstall &&
            IsMatchingInstallerForArchitecture(update.InstallerAssetName, RuntimeInformation.ProcessArchitecture) &&
            UpdatePolicy.IsTrustedReleaseDownloadUrl(update.InstallerDownloadUrl) &&
            UpdatePolicy.IsTrustedReleaseDownloadUrl(update.ChecksumsDownloadUrl);

        if (!canUseInstaller)
        {
            return OpenReleasePageFallback(update);
        }

        string? partPath = null;
        try
        {
            reportProgress?.Invoke(null, "Fetching SHA256SUMS.txt…");
            var checksumsText = await DownloadStringTrustedAsync(update.ChecksumsDownloadUrl!, cancellationToken)
                .ConfigureAwait(false);
            var expectedHash = UpdatePolicy.FindExpectedSha256(checksumsText, update.InstallerAssetName!);
            if (expectedHash is null)
            {
                return new UpdateInstallResult(
                    UpdateInstallOutcome.Failed,
                    $"Could not find SHA-256 checksum for {update.InstallerAssetName} in SHA256SUMS.txt.");
            }

            Directory.CreateDirectory(_updatesDirectory);
            CleanupOldDownloads();

            var safeFileName = Path.GetFileName(update.InstallerAssetName!);
            if (string.IsNullOrWhiteSpace(safeFileName) ||
                !safeFileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return new UpdateInstallResult(UpdateInstallOutcome.Failed, "Invalid installer asset filename.");
            }

            var finalPath = Path.Combine(_updatesDirectory, safeFileName);
            partPath = finalPath + ".part";

            reportProgress?.Invoke(0.0, $"Downloading v{update.Version}…");
            var actualHash = await DownloadFileWithSha256Async(
                update.InstallerDownloadUrl!,
                partPath,
                progress => reportProgress?.Invoke(progress, $"Downloading v{update.Version}…"),
                cancellationToken).ConfigureAwait(false);

            reportProgress?.Invoke(null, "Verifying SHA-256 checksum…");
            var expectedBytes = Convert.FromHexString(expectedHash);
            var actualBytes = Convert.FromHexString(actualHash);
            if (!CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes))
            {
                TryDelete(partPath);
                return new UpdateInstallResult(
                    UpdateInstallOutcome.Failed,
                    "Downloaded installer failed SHA-256 verification and was deleted.");
            }

            File.Move(partPath, finalPath, overwrite: true);
            partPath = null;

            reportProgress?.Invoke(null, "Launching installer…");
            var startInfo = new ProcessStartInfo
            {
                FileName = finalPath,
                Arguments = "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS",
                UseShellExecute = true,
                WorkingDirectory = _updatesDirectory
            };

            var started = Process.Start(startInfo);
            if (started is null)
            {
                return new UpdateInstallResult(
                    UpdateInstallOutcome.Failed,
                    "Failed to start the downloaded installer process.");
            }

            _lifecycle.Shutdown();

            return new UpdateInstallResult(
                UpdateInstallOutcome.InstallerLaunched,
                $"Installing v{update.Version}…");
        }
        catch (OperationCanceledException)
        {
            TryDelete(partPath);
            throw;
        }
        catch (Exception ex)
        {
            TryDelete(partPath);
            return new UpdateInstallResult(
                UpdateInstallOutcome.Failed,
                $"Update failed: {ex.Message}");
        }
    }

    private static UpdateInstallResult OpenReleasePageFallback(AvailableUpdate update)
    {
        var pageUrl = UpdatePolicy.IsTrustedReleaseDownloadUrl(update.ReleasePageUrl)
            ? update.ReleasePageUrl!
            : UpdateViewModel.DefaultReleasesPageUrl;

        try
        {
            Process.Start(new ProcessStartInfo(pageUrl) { UseShellExecute = true });
            return new UpdateInstallResult(
                UpdateInstallOutcome.OpenedReleasePage,
                $"Opened GitHub Releases page for v{update.Version}.");
        }
        catch (Exception ex)
        {
            return new UpdateInstallResult(
                UpdateInstallOutcome.Failed,
                $"Could not open release page: {ex.Message}");
        }
    }

    private async Task<HttpResponseMessage> GetTrustedResponseAsync(
        string url,
        HttpCompletionOption completionOption,
        CancellationToken cancellationToken)
    {
        var currentUrl = url;
        for (var redirect = 0; redirect <= MaxRedirects; redirect++)
        {
            if (!UpdatePolicy.IsTrustedReleaseDownloadUrl(currentUrl))
            {
                throw new InvalidOperationException("Blocked untrusted download host.");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, currentUrl);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
            var response = await _httpClient.SendAsync(request, completionOption, cancellationToken)
                .ConfigureAwait(false);

            if (response.StatusCode is HttpStatusCode.MovedPermanently
                or HttpStatusCode.Found
                or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect
                or HttpStatusCode.PermanentRedirect)
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (location is null)
                {
                    throw new InvalidOperationException("Redirect response missing Location header.");
                }

                currentUrl = location.IsAbsoluteUri
                    ? location.ToString()
                    : new Uri(new Uri(currentUrl), location).ToString();
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                var code = (int)response.StatusCode;
                response.Dispose();
                throw new HttpRequestException($"Download returned HTTP {code}.");
            }

            return response;
        }

        throw new InvalidOperationException("Too many redirects while downloading update.");
    }

    private async Task<string> DownloadStringTrustedAsync(string url, CancellationToken cancellationToken)
    {
        using var response = await GetTrustedResponseAsync(url, HttpCompletionOption.ResponseContentRead, cancellationToken)
            .ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> DownloadFileWithSha256Async(
        string url,
        string destinationPath,
        Action<double?>? onProgress,
        CancellationToken cancellationToken)
    {
        using var response = await GetTrustedResponseAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        var totalBytes = response.Content.Headers.ContentLength;

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var dest = new FileStream(
            destinationPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            useAsync: true);
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        var buffer = new byte[81920];
        long downloaded = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await dest.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            hasher.AppendData(buffer, 0, read);
            downloaded += read;

            if (totalBytes is > 0)
            {
                onProgress?.Invoke(Math.Clamp((double)downloaded / totalBytes.Value, 0.0, 1.0));
            }
            else
            {
                onProgress?.Invoke(null);
            }
        }

        await dest.FlushAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
    }

    private void CleanupOldDownloads()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(_updatesDirectory))
            {
                TryDelete(file);
            }
        }
        catch
        {
        }
    }

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _httpClient.Dispose();
        }
    }
}
