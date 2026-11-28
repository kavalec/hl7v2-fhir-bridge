using Hl7.Fhir.Model;

namespace Hl7FhirBridge.Core.Mapping;

/// <summary>OBR to DiagnosticReport. The subject and result references are set by the caller.</summary>
public static class DiagnosticReportMapper
{
    /// <param name="obr">The OBR segment.</param>
    /// <param name="facilities">
    /// Placer and filler facilities, used for the identifier system when OBR-2.2 or OBR-3.2 is empty.
    /// For ORU use <see cref="OrderFacilities.ForResult"/>.
    /// </param>
    /// <param name="context">Options and warnings.</param>
    public static DiagnosticReport Map(Hl7Segment obr, OrderFacilities facilities, MappingContext context)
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

        var placer = OrderIdentifiers.Placer(obr.Field(2), facilities, context.Options);
        var filler = OrderIdentifiers.Filler(obr.Field(3), facilities, context.Options);
        if (placer is not null)
        {
            report.Identifier.Add(placer);
            report.BasedOn.Add(BasedOn(placer));
        }
        if (filler is not null) report.Identifier.Add(filler);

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
    /// A logical reference to the order: identifier and type, but no reference string. It stays valid
    /// whether or not the ServiceRequest exists on the server.
    /// </summary>
    internal static ResourceReference BasedOn(Identifier placer) =>
        new() { Type = "ServiceRequest", Identifier = (Identifier)placer.DeepCopy() };

    /// <summary>The filler identifier, which identifies the report for conditional create.</summary>
    public static Identifier? FillerIdentifier(DiagnosticReport report) =>
        report.Identifier.FirstOrDefault(i => i.Type?.Coding.Any(c => c.Code == "FILL") == true);
}
