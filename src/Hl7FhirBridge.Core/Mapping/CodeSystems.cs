namespace Hl7FhirBridge.Core.Mapping;

/// <summary>Turns HL7 v2 coding-system abbreviations (CWE.3, CWE.6) into FHIR system URIs.</summary>
public static class CodeSystems
{
    public const string Loinc = "http://loinc.org";
    public const string Snomed = "http://snomed.info/sct";
    public const string Ucum = "http://unitsofmeasure.org";
    public const string Icd10Cm = "http://hl7.org/fhir/sid/icd-10-cm";

    public const string V2IdentifierType = "http://terminology.hl7.org/CodeSystem/v2-0203";
    public const string V2DiagnosticServiceSection = "http://terminology.hl7.org/CodeSystem/v2-0074";
    public const string ObservationInterpretation = "http://terminology.hl7.org/CodeSystem/v3-ObservationInterpretation";
    public const string ObservationCategory = "http://terminology.hl7.org/CodeSystem/observation-category";

    private const string UnknownPrefix = "urn:hl7v2:codesystem:";

    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["LN"] = Loinc,
        ["SCT"] = Snomed,
        ["UCUM"] = Ucum,
        ["I10"] = Icd10Cm,
    };

    /// <summary>
    /// The FHIR URI for <paramref name="abbreviation"/>. An unknown abbreviation becomes
    /// <c>urn:hl7v2:codesystem:&lt;ABBR&gt;</c>. An empty one means no system was sent, so the result is null.
    /// </summary>
    public static string? ToUri(string abbreviation)
    {
        var abbr = abbreviation.Trim();
        if (abbr.Length == 0) return null;
        return Known.TryGetValue(abbr, out var uri) ? uri : UnknownPrefix + abbr;
    }
}
