namespace Hl7FhirBridge.Core.Server;

/// <summary>
/// A FHIR server rejected a request. <see cref="Issues"/> holds its OperationOutcome, if it sent one, and
/// <paramref name="summary"/> is our own one-line explanation when we can give one (for example for a 412).
/// </summary>
public sealed class FhirServerException(int statusCode, IReadOnlyList<OutcomeIssue> issues, string? rawBody,
    string? summary = null)
    : Exception(BuildMessage(statusCode, issues, rawBody, summary))
{
    public int StatusCode { get; } = statusCode;
    public IReadOnlyList<OutcomeIssue> Issues { get; } = issues;

    private static string BuildMessage(int status, IReadOnlyList<OutcomeIssue> issues, string? rawBody, string? summary)
    {
        var head = summary is null ? $"HTTP {status}:" : $"HTTP {status}: {summary}.";
        if (issues.Count > 0) return head + string.Concat(issues.Select(i => $"{Environment.NewLine}  {i}"));
        if (summary is not null) return head;

        var body = rawBody?.Trim() ?? string.Empty;
        if (body.Length > 500) body = body[..500] + "...";
        return body.Length > 0 ? $"HTTP {status}: {body}" : $"HTTP {status} with an empty body.";
    }
}
