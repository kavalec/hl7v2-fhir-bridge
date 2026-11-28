using Hl7.Fhir.Model;

namespace Hl7FhirBridge.Core.Server;

/// <summary>One OperationOutcome issue, flattened for display.</summary>
public sealed record OutcomeIssue(string Severity, string Code, string Message, string? Location)
{
    public bool IsError => Severity is "error" or "fatal";
    public bool IsWarning => Severity == "warning";

    public override string ToString() =>
        Location is null ? $"{Severity} [{Code}] {Message}" : $"{Severity} [{Code}] {Message} (at {Location})";

    public static IReadOnlyList<OutcomeIssue> From(OperationOutcome? outcome) =>
        outcome is null
            ? []
            : outcome.Issue.Select(i => new OutcomeIssue(
                // JsonValue is the FHIR literal ("not-found"), not the C# enum name ("NotFound").
                Severity: i.SeverityElement?.JsonValue as string ?? "unknown",
                Code: i.CodeElement?.JsonValue as string ?? "unknown",
                // Diagnostics is free text and details.text is the coded explanation. Servers fill one or the other.
                Message: FirstNonEmpty(i.Diagnostics, i.Details?.Text, i.Details?.Coding.FirstOrDefault()?.Display) ?? "(no message)",
                Location: FirstNonEmpty(i.Expression.FirstOrDefault(), i.Location.FirstOrDefault())))
              .ToList();

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
}
