using Hl7.Fhir.Model;

namespace Hl7FhirBridge.Core.Mapping;

/// <summary>The <c>identifier=&lt;system&gt;|&lt;value&gt;</c> search used for conditional create and conditional update.</summary>
public static class IdentifierQuery
{
    /// <summary>
    /// <c>identifier=&lt;system&gt;|&lt;value&gt;</c>, or null when the identifier lacks a system or a value. A
    /// search without a system could match another organization's identifier, so it isn't used. FHIR
    /// search escapes <c>\ | , $</c> with a backslash. The whole token is then percent-encoded, so
    /// <c>|</c>, <c>:</c> and <c>/</c> arrive intact.
    /// </summary>
    public static string? For(Identifier identifier)
    {
        var system = identifier.System?.Trim();
        var value = identifier.Value?.Trim();
        if (string.IsNullOrEmpty(system) || string.IsNullOrEmpty(value)) return null;

        return "identifier=" + Uri.EscapeDataString($"{EscapeToken(system)}|{EscapeToken(value)}");
    }

    private static string EscapeToken(string s) =>
        s.Replace(@"\", @"\\").Replace("|", @"\|").Replace(",", @"\,").Replace("$", @"\$");
}
