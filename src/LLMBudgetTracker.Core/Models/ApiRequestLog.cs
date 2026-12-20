namespace LLMBudgetTracker.Core.Models;

public sealed record ApiRequestLog(
    Guid Id,
    DateTimeOffset Timestamp,
    string Endpoint,
    string RequestUrl,
    string? RequestMethod,
    IReadOnlyDictionary<string, string>? RequestHeaders,
    IReadOnlyDictionary<string, string>? RequestQueryParams,
    int? StatusCode,
    string ResponseBody,
    string? ErrorMessage,
    IReadOnlyList<ApiRequestLog.ExtractedField> ExtractedFields)
{
    public sealed record ExtractedField(string Name, string Value)
    {
        public string Id => Name;
    }
}
