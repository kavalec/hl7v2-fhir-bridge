using Hl7.Fhir.Model;

namespace Hl7FhirBridge.Core.Mapping;

/// <summary>OBR to DiagnosticReport. The subject and result references are set by the caller.</summary>
public static class DiagnosticReportMapper
{
    public static DiagnosticReport Map(Hl7Segment obr, MappingContext context)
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

        AddIdentifier(report, obr.Field(2), "PLAC", "Placer Identifier", context.Options);
        AddIdentifier(report, obr.Field(3), "FILL", "Filler Identifier", context.Options);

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

    /// <summary>EI: .1 entity identifier, .2 namespace ID (used as the assigning authority).</summary>
    private static void AddIdentifier(DiagnosticReport report, Hl7Field field, string typeCode, string typeDisplay,
        MappingOptions options)
    {
        var ei = field.Repetitions.FirstOrDefault();
        var value = ei?.GetComponent(1) ?? string.Empty;
        if (value.Length == 0) return;

        report.Identifier.Add(new Identifier
        {
            Value = value,
            System = options.IdentifierSystemFor(ei!.GetComponent(2)),
            Type = V2Types.Concept(CodeSystems.V2IdentifierType, typeCode, typeDisplay),
        });
    }
}
