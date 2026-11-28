using Hl7.Fhir.Model;

namespace Hl7FhirBridge.Core.Mapping;

/// <summary>XCN (ORC-12, OBR-16 and similar) to Practitioner.</summary>
public static class PractitionerMapper
{
    public const string NpiSystem = "http://hl7.org/fhir/sid/us-npi";

    /// <summary>
    /// XCN: .1 ID, .2 family, .3 given, .4 middle, .5 suffix, .6 prefix, .9 assigning authority,
    /// .13 identifier type. The identifier is an NPI when .9 or .13 is "NPI". Returns null when the XCN has
    /// neither an ID nor a name.
    /// </summary>
    public static Practitioner? Map(Hl7Repetition xcn, MappingOptions options)
    {
        var practitioner = new Practitioner();

        var id = xcn.GetComponent(1).Trim();
        if (id.Length > 0)
        {
            var authority = xcn.GetSubcomponent(9, 1).Trim();
            var typeCode = xcn.GetComponent(13).Trim();
            var isNpi = authority.Equals("NPI", StringComparison.OrdinalIgnoreCase)
                        || typeCode.Equals("NPI", StringComparison.OrdinalIgnoreCase);

            var identifier = new Identifier
            {
                Value = id,
                System = isNpi ? NpiSystem : options.IdentifierSystemFor(authority),
            };
            if (typeCode.Length > 0) identifier.Type = new CodeableConcept(CodeSystems.V2IdentifierType, typeCode);
            practitioner.Identifier.Add(identifier);
        }

        var family = xcn.GetSubcomponent(2, 1).Trim();
        string[] given = [.. new[] { xcn.GetComponent(3), xcn.GetComponent(4) }.Select(g => g.Trim()).Where(g => g.Length > 0)];
        var suffix = xcn.GetComponent(5).Trim();
        var prefix = xcn.GetComponent(6).Trim();
        if (family.Length > 0 || given.Length > 0)
        {
            practitioner.Name.Add(new HumanName
            {
                Family = family.Length > 0 ? family : null,
                Given = given,
                Prefix = prefix.Length > 0 ? [prefix] : [],
                Suffix = suffix.Length > 0 ? [suffix] : [],
            });
        }

        return practitioner.Identifier.Count > 0 || practitioner.Name.Count > 0 ? practitioner : null;
    }

    /// <summary>The first repetition of <paramref name="field"/> that holds an ID or family name, or null.</summary>
    internal static Hl7Repetition? FirstProvider(Hl7Field field) =>
        field.Repetitions.FirstOrDefault(r => r.GetComponent(1).Trim().Length > 0 || r.GetSubcomponent(2, 1).Trim().Length > 0);
}
