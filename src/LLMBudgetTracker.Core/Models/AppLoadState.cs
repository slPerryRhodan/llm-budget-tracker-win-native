namespace LLMBudgetTracker.Core.Models;

public enum AppLoadState
{
    NotConfigured,
    Loading,
    Refreshing,
    Loaded,
    RateLimited,
    AuthError,
    NetworkError,
    Offline,
    InvalidData,
    NoBudget,
    UnknownError
}

public enum ConnectionTestResult
{
    Connected,
    InvalidUrl,
    AuthFailed,
    ServerUnreachable,
    TestFailed
}

public enum DiagnosticLoggingMode
{
    Disabled,
    Full
}

public static class ConnectionTestResultExtensions
{
    public static string Message(this ConnectionTestResult result) => result switch
    {
        ConnectionTestResult.Connected => "Connected",
        ConnectionTestResult.InvalidUrl => "Invalid URL",
        ConnectionTestResult.AuthFailed => "Authentication failed",
        ConnectionTestResult.ServerUnreachable => "Server unreachable",
        ConnectionTestResult.TestFailed => "Connection test failed",
        _ => "Connection test failed"
    };

    public static bool IsSuccess(this ConnectionTestResult result) =>
        result == ConnectionTestResult.Connected;
}
