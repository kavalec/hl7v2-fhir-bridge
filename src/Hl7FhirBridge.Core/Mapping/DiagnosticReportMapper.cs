using Hl7.Fhir.Model;

namespace Hl7FhirBridge.Core.Mapping;

/// <summary>OBR to DiagnosticReport. The subject and result references are set by the caller.</summary>
public static class DiagnosticReportMapper
{
    /// <param name="obr">The OBR segment.</param>
    /// <param name="msh">
    /// The message header. It supplies the identifier system when OBR-2.2 or OBR-3.2 is empty: MSH-6
    /// (receiving facility) for the placer and MSH-4 (sending facility) for the filler. It can be null.
    /// </param>
    /// <param name="context">Options and warnings.</param>
    public static DiagnosticReport Map(Hl7Segment obr, Hl7Segment? msh, MappingContext context)
    {
        var setId = obr.GetField(1);
        var where = setId.Length > 0 ? $"OBR[{setId}]" : "OBR";
        var zone = context.Options.DefaultTimeZone;

        var report = new DiagnosticReport
        {
            Status = V2Types.ResultStatus(obr.GetField(25),
                DiagnosticReport.DiagnosticReportStatus.Final, DiagnosticReport.DiagnosticReportStatus.Preliminary,
                DiagnosticReport.DiagnosticReportStatus.Corrected, DiagnosticReport.DiagnosticReportStatus.Cancelled,
                DiagnosticReport.DiagnosticReportStatus.Unknown),
            Category = [V2Types.Concept(CodeSystems.V2DiagnosticServiceSection, "LAB", "Laboratory")],
            // Null when OBR-4 is empty. That is warned below and FHIR validation rejects it, which is intended.
            Code = V2Types.CodeableConcept(obr.Field(4).Repetitions.FirstOrDefault() ?? Hl7Repetition.Empty)!,
        };

        if (report.Code is null) context.Warn($"{where}: OBR-4 (universal service identifier) is empty.");

        // ORU^R01 comes from the filler (the lab, MSH-4) and goes to the placer (the ordering system, MSH-6).
        AddIdentifier(report, obr.Field(2), "PLAC", "Placer Identifier",
            "urn:hl7v2:placer:", msh?.GetComponent(6, 1) ?? string.Empty, context.Options);
        AddIdentifier(report, obr.Field(3), "FILL", "Filler Identifier",
            "urn:hl7v2:filler:", msh?.GetComponent(4, 1) ?? string.Empty, context.Options);

        var observed = obr.GetField(7);
        if (observed.Length > 0)
        {
            var fhir = V2DateTime.ToFhirDateTime(observed, zone);
            if (fhir is null) context.Warn($"{where}: could not parse OBR-7 '{observed}'.");
            else report.Effective = new FhirDateTime(fhir);
        }

        var issued = obr.GetField(22);
        if (issued.Length > 0)
        {
            report.Issued = V2DateTime.ToInstant(issued, zone);
            if (report.Issued is null) context.Warn($"{where}: OBR-22 '{issued}' is not a full timestamp, so issued was left out.");
        }

        return report;
    }

    /// <summary>
    /// EI: .1 entity identifier, .2 namespace ID. The system comes from the namespace through the
    /// assigning-authority map when .2 is present. Otherwise it is <paramref name="fallbackPrefix"/> plus the
    /// MSH facility, and it is left unset when that facility is empty too.
    /// </summary>
    private static void AddIdentifier(DiagnosticReport report, Hl7Field field, string typeCode, string typeDisplay,
        string fallbackPrefix, string fallbackFacility, MappingOptions options)
    {
        var ei = field.Repetitions.FirstOrDefault();
        var value = ei?.GetComponent(1) ?? string.Empty;
        if (value.Length == 0) return;

        var facility = fallbackFacility.Trim();
        report.Identifier.Add(new Identifier
        {
            Value = value,
            System = options.IdentifierSystemFor(ei!.GetComponent(2))
                     ?? (facility.Length > 0 ? fallbackPrefix + facility : null),
            Type = V2Types.Concept(CodeSystems.V2IdentifierType, typeCode, typeDisplay),
        });
    }
}
