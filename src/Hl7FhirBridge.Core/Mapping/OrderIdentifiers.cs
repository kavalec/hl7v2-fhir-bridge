using Hl7.Fhir.Model;

namespace Hl7FhirBridge.Core.Mapping;

/// <summary>
/// The placer (ordering) and filler (performing) facility names, taken from the HD namespace ID in MSH.
/// Which MSH field holds which depends on the message direction, so each message type picks its own.
/// </summary>
public sealed record OrderFacilities(string Placer, string Filler)
{
    public static OrderFacilities None { get; } = new(string.Empty, string.Empty);

    /// <summary>ORU goes from the filler (MSH-4, sending) to the placer (MSH-6, receiving).</summary>
    public static OrderFacilities ForResult(Hl7Segment msh) => new(msh.GetComponent(6, 1), msh.GetComponent(4, 1));

    /// <summary>ORM goes from the placer (MSH-4, sending) to the filler (MSH-6, receiving).</summary>
    public static OrderFacilities ForOrder(Hl7Segment msh) => new(msh.GetComponent(4, 1), msh.GetComponent(6, 1));
}

/// <summary>Placer and filler order numbers (EI) as FHIR identifiers, shared by ServiceRequest and DiagnosticReport.</summary>
public static class OrderIdentifiers
{
    public const string PlacerPrefix = "urn:hl7v2:placer:";
    public const string FillerPrefix = "urn:hl7v2:filler:";

    public static Identifier? Placer(Hl7Field ei, OrderFacilities facilities, MappingOptions options) =>
        Build(ei, "PLAC", "Placer Identifier", PlacerPrefix, facilities.Placer, options);

    public static Identifier? Filler(Hl7Field ei, OrderFacilities facilities, MappingOptions options) =>
        Build(ei, "FILL", "Filler Identifier", FillerPrefix, facilities.Filler, options);

    /// <summary>
    /// EI: .1 entity identifier, .2 namespace ID. The system comes from the namespace through the
    /// assigning-authority map when .2 is present. Otherwise it is the prefix plus the facility, and it is
    /// left unset when the facility is empty too.
    /// </summary>
    private static Identifier? Build(Hl7Field field, string typeCode, string typeDisplay, string fallbackPrefix,
        string fallbackFacility, MappingOptions options)
    {
        var ei = field.Repetitions.FirstOrDefault();
        var value = ei?.GetComponent(1).Trim() ?? string.Empty;
        if (value.Length == 0) return null;

        var facility = fallbackFacility.Trim();
        return new Identifier
        {
            Value = value,
            System = options.IdentifierSystemFor(ei!.GetComponent(2))
                     ?? (facility.Length > 0 ? fallbackPrefix + facility : null),
            Type = V2Types.Concept(CodeSystems.V2IdentifierType, typeCode, typeDisplay),
        };
    }

    /// <summary>True when the field holds an order number (EI.1).</summary>
    internal static bool HasValue(Hl7Field ei) =>
        (ei.Repetitions.FirstOrDefault()?.GetComponent(1).Trim().Length ?? 0) > 0;
}
