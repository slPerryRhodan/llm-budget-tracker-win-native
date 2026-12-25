using LLMBudgetTracker.Core.Models;

namespace LLMBudgetTracker.Core.Services;

public interface ISecretStore
{
    void Save(string secret);
    string Load();
    void Delete();
    bool IsConfigured { get; }
}

public enum SecretStoreErrorCode
{
    EncodingFailed,
    SaveFailed,
    NotFound
}

public sealed class SecretStoreException : Exception
{
    public SecretStoreErrorCode Code { get; }
    public int? NativeErrorCode { get; }

    public SecretStoreException(SecretStoreErrorCode code, string message, int? nativeErrorCode = null)
        : base(message)
    {
        Code = code;
        NativeErrorCode = nativeErrorCode;
    }

    public static SecretStoreException NotFound() =>
        new(SecretStoreErrorCode.NotFound, "No API key found — please configure one in Settings");

    public static SecretStoreException SaveFailed(int errorCode) =>
        new(SecretStoreErrorCode.SaveFailed, $"Credential write failed (Win32 error {errorCode})", errorCode);
}

public enum EncryptedStoreErrorCode
{
    KeyUnavailable,
    EncryptionFailed,
    DecryptionFailed
}

public sealed class EncryptedStoreException : Exception
{
    public EncryptedStoreErrorCode Code { get; }

    public EncryptedStoreException(EncryptedStoreErrorCode code, string message, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
    }
}

public interface IEncryptedStore
{
    void Set(byte[] data, string key);
    byte[]? GetData(string key);
    void Remove(string key);
}

public interface ISettingsStore
{
    string? GetString(string key);
    void SetString(string key, string value);
    int? GetInt(string key);
    void SetInt(string key, int value);
    double? GetDouble(string key);
    void SetDouble(string key, double value);
    bool? GetBool(string key);
    void SetBool(string key, bool value);
    DateTimeOffset? GetDateTimeOffset(string key);
    void SetDateTimeOffset(string key, DateTimeOffset value);
    void Remove(string key);
    void RemoveAll();
}

public interface IAutoStartService
{
    bool IsEnabled { get; }
    void SetEnabled(bool enabled);
}

public interface INetworkMonitor : IDisposable
{
    bool IsConnected { get; }
    event Action? BecameReachable;
    event Action? BecameUnreachable;
}

public interface IClipboardService
{
    void SetText(string text);
}

public interface IAppLifecycleService
{
    void Relaunch();
    void Shutdown();
}

public interface IUpdateChecking
{
    Task<ReleaseInfo> FetchLatestReleaseAsync(CancellationToken cancellationToken = default);
}

public enum UpdateInstallOutcome
{
    InstallerLaunched,
    OpenedReleasePage,
    Failed
}

public sealed record UpdateInstallResult(
    UpdateInstallOutcome Outcome,
    string Message);

public interface IUpdateInstaller
{
    Task<UpdateInstallResult> InstallUpdateAsync(
        AvailableUpdate update,
        Action<double?, string>? reportProgress = null,
        CancellationToken cancellationToken = default);
}

public interface IAntigravityCliClient
{
    string? DetectCliPath(string? customPath = null);

    Task<AntigravityCliUsageResult> FetchUsageAsync(
        string? customCliPath = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AntigravityModelVariant>> FetchModelsAsync(
        string? customCliPath = null,
        CancellationToken cancellationToken = default);

    string? ReadActiveModelSetting();
}

public interface INotificationService
{
    void Show(string title, string message, bool isWarning = false);
}
