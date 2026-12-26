using System.Globalization;
using System.IO;
using System.Text;
using LLMBudgetTracker.Core.Services;

namespace LLMBudgetTracker.App.Services;

/// <summary>
/// Writes sanitized unhandled exception diagnostics to %LOCALAPPDATA%\LLMBudgetTracker\crash.log
/// with size rotation so background tray crashes are diagnosable without leaking secrets.
/// </summary>
public static class CrashLogger
{
    private const long MaxLogBytes = 256 * 1024;
    private static readonly object Gate = new();

    public static string DefaultLogPath => Path.Combine(AppDataPaths.RootDirectory, "crash.log");

    public static void Log(string source, Exception? exception, string? logPath = null)
    {
        if (exception is null) return;

        var target = logPath ?? DefaultLogPath;
        try
        {
            var timestamp = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            var sanitized = ResponseSanitizer.Sanitize(exception.ToString());
            var entry = new StringBuilder()
                .AppendLine($"[{timestamp}] [{source}] v{UpdateChecker.AppVersion}")
                .AppendLine(sanitized)
                .AppendLine(new string('-', 60))
                .ToString();

            lock (Gate)
            {
                var dir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                if (File.Exists(target) && new FileInfo(target).Length > MaxLogBytes)
                {
                    var backup = target + ".old";
                    File.Move(target, backup, overwrite: true);
                }

                File.AppendAllText(target, entry, Encoding.UTF8);
            }
        }
        catch
        {
            // Never throw from a crash logger.
        }
    }
}
