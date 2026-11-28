namespace Hl7FhirBridge.Core.Server;

/// <summary>A FHIR server rejected a request. <see cref="Issues"/> holds its OperationOutcome, if it sent one.</summary>
public sealed class FhirServerException(int statusCode, IReadOnlyList<OutcomeIssue> issues, string? rawBody)
    : Exception(BuildMessage(statusCode, issues, rawBody))
{
    public int StatusCode { get; } = statusCode;
    public IReadOnlyList<OutcomeIssue> Issues { get; } = issues;

    private static string BuildMessage(int status, IReadOnlyList<OutcomeIssue> issues, string? rawBody)
    {
        if (issues.Count > 0) return $"HTTP {status}:" + string.Concat(issues.Select(i => $"{Environment.NewLine}  {i}"));

        var body = rawBody?.Trim() ?? string.Empty;
        if (body.Length > 500) body = body[..500] + "...";
        return body.Length > 0 ? $"HTTP {status}: {body}" : $"HTTP {status} with an empty body.";
    }
}
