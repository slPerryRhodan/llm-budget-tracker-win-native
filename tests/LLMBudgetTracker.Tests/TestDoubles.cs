using System.Net;
using System.Text;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;

namespace LLMBudgetTracker.Tests;

internal sealed class InMemorySettingsStore : ISettingsStore
{
    private readonly Dictionary<string, object> _values = new(StringComparer.Ordinal);

    public string? GetString(string key) =>
        _values.TryGetValue(key, out var v) ? v as string : null;

    public void SetString(string key, string value) => _values[key] = value;

    public int? GetInt(string key) =>
        _values.TryGetValue(key, out var v) && v is int i ? i : null;

    public void SetInt(string key, int value) => _values[key] = value;

    public double? GetDouble(string key) =>
        _values.TryGetValue(key, out var v) && v is double d ? d : null;

    public void SetDouble(string key, double value) => _values[key] = value;

    public bool? GetBool(string key) =>
        _values.TryGetValue(key, out var v) && v is bool b ? b : null;

    public void SetBool(string key, bool value) => _values[key] = value;

    public DateTimeOffset? GetDateTimeOffset(string key) =>
        _values.TryGetValue(key, out var v) && v is DateTimeOffset dto ? dto : null;

    public void SetDateTimeOffset(string key, DateTimeOffset value) => _values[key] = value;

    public void Remove(string key) => _values.Remove(key);

    public void RemoveAll() => _values.Clear();
}

internal sealed class InMemorySecretStore : ISecretStore
{
    private string? _secret;

    public bool IsConfigured => !string.IsNullOrEmpty(_secret);

    public void Save(string secret) => _secret = secret;

    public string Load() => _secret ?? throw SecretStoreException.NotFound();

    public void Delete() => _secret = null;
}

internal sealed class InMemoryEncryptedStore : IEncryptedStore
{
    private readonly Dictionary<string, byte[]> _data = new(StringComparer.Ordinal);
    public EncryptedStoreErrorCode? FailNextReadWith { get; set; }

    public void Set(byte[] data, string key) => _data[key] = [.. data];

    public byte[]? GetData(string key)
    {
        if (FailNextReadWith is not null)
        {
            var code = FailNextReadWith.Value;
            FailNextReadWith = null;
            throw new EncryptedStoreException(code, $"Simulated {code}");
        }

        return _data.TryGetValue(key, out var bytes) ? [.. bytes] : null;
    }

    public void Remove(string key) => _data.Remove(key);
    public bool ContainsKey(string key) => _data.ContainsKey(key);
}

internal sealed class MockHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
    : HttpMessageHandler
{
    public List<Uri> RequestedUris { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is not null)
        {
            RequestedUris.Add(request.RequestUri);
        }

        return await handler(request, cancellationToken).ConfigureAwait(false);
    }

    public static HttpResponseMessage JsonResponse(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
}

internal sealed class FakeNetworkMonitor(bool connected = true) : INetworkMonitor
{
    public bool IsConnected { get; private set; } = connected;
    public event Action? BecameReachable;
    public event Action? BecameUnreachable;

    public void SetConnected(bool value)
    {
        if (IsConnected == value) return;
        IsConnected = value;
        if (value) BecameReachable?.Invoke();
        else BecameUnreachable?.Invoke();
    }

    public void Dispose() { }
}

internal sealed class FakeClipboardService : IClipboardService
{
    public string? LastText { get; private set; }
    public void SetText(string text) => LastText = text;
}

internal sealed class FakeLifecycleService : IAppLifecycleService
{
    public bool Relaunched { get; private set; }
    public bool ShutDown { get; private set; }
    public void Relaunch() => Relaunched = true;
    public void Shutdown() => ShutDown = true;
}

internal sealed class FakeUpdateChecker : IUpdateChecking
{
    public Func<CancellationToken, Task<ReleaseInfo>>? Handler { get; set; }
    public int CallCount { get; private set; }

    public async Task<ReleaseInfo> FetchLatestReleaseAsync(CancellationToken cancellationToken = default)
    {
        CallCount++;
        if (Handler is null) throw new InvalidOperationException("No handler configured.");
        return await Handler(cancellationToken).ConfigureAwait(false);
    }
}

internal sealed class FakeUpdateInstaller : IUpdateInstaller
{
    public Func<AvailableUpdate, Action<double?, string>?, CancellationToken, Task<UpdateInstallResult>>? Handler { get; set; }
    public List<AvailableUpdate> Calls { get; } = [];

    public async Task<UpdateInstallResult> InstallUpdateAsync(
        AvailableUpdate update,
        Action<double?, string>? reportProgress = null,
        CancellationToken cancellationToken = default)
    {
        Calls.Add(update);
        if (Handler is not null)
        {
            return await Handler(update, reportProgress, cancellationToken).ConfigureAwait(false);
        }

        reportProgress?.Invoke(0.5, "Downloading…");
        return new UpdateInstallResult(UpdateInstallOutcome.InstallerLaunched, $"Installing v{update.Version}…");
    }
}

internal sealed class FakeAntigravityCliClient : IAntigravityCliClient
{
    public string? DetectedPath { get; set; } = @"C:\tools\agy.exe";
    public string? ActiveModel { get; set; } = "Gemini Neon (High)";
    public Func<string?, CancellationToken, Task<AntigravityCliUsageResult>>? UsageHandler { get; set; }
    public Func<string?, CancellationToken, Task<IReadOnlyList<AntigravityModelVariant>>>? ModelsHandler { get; set; }
    public int UsageCalls { get; private set; }
    public int ModelsCalls { get; private set; }

    public string? DetectCliPath(string? customPath = null) =>
        !string.IsNullOrWhiteSpace(customPath) ? customPath : DetectedPath;

    public async Task<AntigravityCliUsageResult> FetchUsageAsync(
        string? customCliPath = null,
        CancellationToken cancellationToken = default)
    {
        UsageCalls++;
        if (UsageHandler is null) throw new FileNotFoundException("agy not configured in fake.");
        return await UsageHandler(customCliPath, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AntigravityModelVariant>> FetchModelsAsync(
        string? customCliPath = null,
        CancellationToken cancellationToken = default)
    {
        ModelsCalls++;
        if (ModelsHandler is null) return [];
        return await ModelsHandler(customCliPath, cancellationToken).ConfigureAwait(false);
    }

    public string? ReadActiveModelSetting() => ActiveModel;
}

internal sealed class FakeNotificationService : INotificationService
{
    public List<(string Title, string Message, bool IsWarning)> Sent { get; } = [];

    public void Show(string title, string message, bool isWarning = false) =>
        Sent.Add((title, message, isWarning));
}
