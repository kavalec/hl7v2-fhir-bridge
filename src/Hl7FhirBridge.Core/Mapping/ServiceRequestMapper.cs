using Hl7.Fhir.Model;

namespace Hl7FhirBridge.Core.Mapping;

/// <summary>ORC + OBR to ServiceRequest. The subject and requester references are set by the caller.</summary>
public static class ServiceRequestMapper
{
    /// <param name="orc">The common order segment, or null if the order has none.</param>
    /// <param name="obr">The observation request segment.</param>
    /// <param name="facilities">Placer and filler facilities. For ORM use <see cref="OrderFacilities.ForOrder"/>.</param>
    /// <param name="context">Options and warnings.</param>
    public static ServiceRequest Map(Hl7Segment? orc, Hl7Segment obr, OrderFacilities facilities, MappingContext context)
    {
        var setId = obr.GetField(1);
        var where = setId.Length > 0 ? $"OBR[{setId}]" : "OBR";

        var request = new ServiceRequest
        {
            Status = MapStatus(orc?.GetField(1) ?? string.Empty),
            Intent = RequestIntent.Order,
            // Null when OBR-4 is empty. That is warned below and FHIR validation rejects it, which is intended.
            Code = V2Types.CodeableConcept(obr.Field(4).Repetitions.FirstOrDefault() ?? Hl7Repetition.Empty)!,
        };

        if (request.Code is null) context.Warn($"{where}: OBR-4 (universal service identifier) is empty.");

        // ORC carries the order numbers. OBR repeats them in most feeds and is the fallback.
        var placerField = orc is not null && OrderIdentifiers.HasValue(orc.Field(2)) ? orc.Field(2) : obr.Field(2);
        var fillerField = orc is not null && OrderIdentifiers.HasValue(orc.Field(3)) ? orc.Field(3) : obr.Field(3);
        if (OrderIdentifiers.Placer(placerField, facilities, context.Options) is { } placer) request.Identifier.Add(placer);
        if (OrderIdentifiers.Filler(fillerField, facilities, context.Options) is { } filler) request.Identifier.Add(filler);

        var priority = obr.GetComponent(27, 6).Trim();
        if (priority.Length > 0)
        {
            request.Priority = MapPriority(priority);
            if (request.Priority is null) context.Warn($"{where}: OBR-27.6 priority '{priority}' is not mapped.");
        }

        var authored = orc?.GetField(9) ?? string.Empty;
        if (authored.Length > 0)
        {
            request.AuthoredOn = V2DateTime.ToFhirDateTime(authored, context.Options.DefaultTimeZone);
            if (request.AuthoredOn is null) context.Warn($"ORC-9: could not parse '{authored}'.");
        }

        return request;
    }

    /// <summary>ORC-1 order control: NW active, CA or DC revoked, HD on-hold, anything else unknown.</summary>
    internal static RequestStatus MapStatus(string orderControl) =>
        orderControl.Trim().ToUpperInvariant() switch
        {
            "NW" => RequestStatus.Active,
            "CA" or "DC" => RequestStatus.Revoked,
            "HD" => RequestStatus.OnHold,
            _ => RequestStatus.Unknown,
        };

    /// <summary>OBR-27.6: R routine, S stat, A asap. Other codes give null.</summary>
    internal static RequestPriority? MapPriority(string priority) =>
        priority.Trim().ToUpperInvariant() switch
        {
            "R" => RequestPriority.Routine,
            "S" => RequestPriority.Stat,
            "A" => RequestPriority.Asap,
            _ => null,
        };

    /// <summary>The ordering provider: ORC-12, falling back to OBR-16.</summary>
    public static Hl7Repetition? OrderingProvider(Hl7Segment? orc, Hl7Segment obr) =>
        (orc is null ? null : PractitionerMapper.FirstProvider(orc.Field(12))) ?? PractitionerMapper.FirstProvider(obr.Field(16));

    /// <summary>The placer identifier, which identifies the order for conditional create.</summary>
    public static Identifier? PlacerIdentifier(ServiceRequest request) =>
        request.Identifier.FirstOrDefault(i => i.Type?.Coding.Any(c => c.Code == "PLAC") == true);
}
