using System.Diagnostics;
using System.IO;
using System.Text;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;

namespace LLMBudgetTracker.App.Services;

/// <summary>
/// Windows implementation of IAntigravityCliClient invoking the installed `agy` CLI
/// (`agy usage --json` and on-demand `agy models`) with hidden windows and timeouts,
/// plus read-only inspection of `~/.gemini/antigravity-cli/settings.json` for active model metadata.
/// </summary>
public sealed class AntigravityCliService : IAntigravityCliClient
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(15);

    public string? DetectCliPath(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            var expanded = Environment.ExpandEnvironmentVariables(customPath.Trim().Trim('"'));
            if (File.Exists(expanded))
            {
                return expanded;
            }
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        var candidates = new[] { "agy.exe", "agy.cmd", "agy.bat" };
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (var name in candidates)
            {
                try
                {
                    var full = Path.Combine(dir.Trim('"'), name);
                    if (File.Exists(full))
                    {
                        return full;
                    }
                }
                catch
                {
                }
            }
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var fallbackPaths = new[]
        {
            Path.Combine(localAppData, "Programs", "Antigravity", "agy.exe"),
            Path.Combine(localAppData, "Antigravity", "bin", "agy.exe"),
            Path.Combine(userProfile, ".gemini", "antigravity-cli", "bin", "agy.exe"),
            Path.Combine(userProfile, ".local", "bin", "agy.exe")
        };

        foreach (var path in fallbackPaths)
        {
            try
            {
                if (File.Exists(path))
                {
                    return path;
                }
            }
            catch
            {
            }
        }

        return null;
    }

    public async Task<AntigravityCliUsageResult> FetchUsageAsync(
        string? customCliPath = null,
        CancellationToken cancellationToken = default)
    {
        var cliPath = DetectCliPath(customCliPath)
            ?? throw new FileNotFoundException("Antigravity CLI (`agy`) was not found on PATH or at the configured path.");

        var (exitCode, stdout, stderr) = await RunCliAsync(cliPath, "usage --json", cancellationToken).ConfigureAwait(false);
        var combinedError = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;

        if (exitCode != 0 && string.IsNullOrWhiteSpace(stdout))
        {
            ClassifyAndThrowCliError(exitCode, combinedError);
        }

        if (IsAuthErrorMessage(combinedError) && !stdout.Contains("\"SUCCESS\"", StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("Antigravity CLI is not signed in. Run `agy login` in a terminal.");
        }

        var activeModel = ReadActiveModelSetting();
        var snapshot = AntigravityUsageParser.ParseUsageJson(stdout, DateTimeOffset.Now, activeModel);
        return new AntigravityCliUsageResult(snapshot, stdout.Trim(), cliPath);
    }

    public async Task<IReadOnlyList<AntigravityModelVariant>> FetchModelsAsync(
        string? customCliPath = null,
        CancellationToken cancellationToken = default)
    {
        var cliPath = DetectCliPath(customCliPath)
            ?? throw new FileNotFoundException("Antigravity CLI (`agy`) was not found on PATH or at the configured path.");

        var (exitCode, stdout, stderr) = await RunCliAsync(cliPath, "models", cancellationToken).ConfigureAwait(false);
        if (exitCode != 0 && string.IsNullOrWhiteSpace(stdout))
        {
            ClassifyAndThrowCliError(exitCode, string.IsNullOrWhiteSpace(stderr) ? stdout : stderr);
        }

        return AntigravityUsageParser.ParseModelsList(stdout);
    }

    public string? ReadActiveModelSetting()
    {
        try
        {
            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrWhiteSpace(userProfile)) return null;

            var settingsPath = Path.Combine(userProfile, ".gemini", "antigravity-cli", "settings.json");
            if (!File.Exists(settingsPath)) return null;

            var content = File.ReadAllText(settingsPath, Encoding.UTF8);
            return AntigravityUsageParser.ParseActiveModelFromSettingsJson(content);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunCliAsync(
        string cliPath,
        string arguments,
        CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = cliPath,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            }
        };

        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start `{cliPath}`.");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(CommandTimeout);

        var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            return (process.ExitCode, stdout, stderr);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKillProcessTree(process);
            throw new TimeoutException($"Antigravity CLI (`agy {arguments}`) timed out after {(int)CommandTimeout.TotalSeconds}s.");
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            throw;
        }
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
        }
    }

    private static void ClassifyAndThrowCliError(int exitCode, string message)
    {
        if (IsAuthErrorMessage(message))
        {
            throw new UnauthorizedAccessException("Antigravity CLI is not signed in. Run `agy login` in a terminal.");
        }

        var summary = string.IsNullOrWhiteSpace(message)
            ? $"Antigravity CLI exited with code {exitCode}."
            : FirstMeaningfulLine(message);
        throw new InvalidOperationException(summary);
    }

    private static bool IsAuthErrorMessage(string text) =>
        !string.IsNullOrWhiteSpace(text) &&
        (text.Contains("not logged in", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("not signed in", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("unauthenticated", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("agy login", StringComparison.OrdinalIgnoreCase));

    private static string FirstMeaningfulLine(string text)
    {
        foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.Length > 0)
            {
                return line.Length <= 180 ? line : line[..180] + "…";
            }
        }

        return "Antigravity CLI request failed.";
    }
}
