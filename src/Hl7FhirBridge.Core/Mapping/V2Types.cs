using Hl7.Fhir.Model;

namespace Hl7FhirBridge.Core.Mapping;

/// <summary>Conversions for v2 data types that several segments share.</summary>
internal static class V2Types
{
    /// <summary>
    /// CWE/CE to a CodeableConcept: components 1-3 are the primary coding, 4-6 the alternate.
    /// CWE.9 (original text) becomes the text. Returns null when there is no code or text at all.
    /// </summary>
    public static CodeableConcept? CodeableConcept(Hl7Repetition cwe)
    {
        var concept = new CodeableConcept();
        AddCoding(concept, cwe.GetComponent(1), cwe.GetComponent(2), cwe.GetComponent(3));
        AddCoding(concept, cwe.GetComponent(4), cwe.GetComponent(5), cwe.GetComponent(6));

        var originalText = cwe.GetComponent(9);
        if (originalText.Length > 0) concept.Text = originalText;

        return concept.Coding.Count > 0 || concept.Text is not null ? concept : null;
    }

    /// <summary>
    /// A single-coding concept with a display. The SDK's three-argument CodeableConcept constructor sets
    /// <c>text</c>, not <c>coding.display</c>, so it is not used for this.
    /// </summary>
    public static CodeableConcept Concept(string system, string code, string display) =>
        new() { Coding = [new Coding(system, code, display)] };

    private static void AddCoding(CodeableConcept concept, string code, string display, string system)
    {
        if (code.Length == 0 && display.Length == 0) return;
        concept.Coding.Add(new Coding
        {
            System = CodeSystems.ToUri(system),
            Code = code.Length > 0 ? code : null,
            Display = display.Length > 0 ? display : null,
        });
    }

    /// <summary>
    /// The result-status letters shared by OBX-11 and OBR-25. Anything unrecognized maps to
    /// <paramref name="unknown"/>.
    /// </summary>
    public static T ResultStatus<T>(string v2, T final, T preliminary, T corrected, T cancelled, T unknown) =>
        v2.Trim().ToUpperInvariant() switch
        {
            "F" => final,
            "P" => preliminary,
            "C" => corrected,
            "X" => cancelled,
            _ => unknown,
        };
}
