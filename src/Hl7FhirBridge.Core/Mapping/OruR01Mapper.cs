using Hl7.Fhir.Model;

namespace Hl7FhirBridge.Core.Mapping;

/// <summary>
/// ORU^R01 to a FHIR transaction Bundle: a Patient (from the first PID), the ordering Practitioner from
/// each OBR-16, a DiagnosticReport per OBR and an Observation per OBX. Each OBX belongs to the OBR before
/// it. Every entry is a conditional create, so posting the same message twice creates nothing new.
/// </summary>
public sealed class OruR01Mapper(MappingOptions? options = null, Func<Guid>? newId = null)
{
    private readonly MappingOptions _options = options ?? new MappingOptions();
    private readonly Func<Guid> _newId = newId ?? Guid.NewGuid;

    public MappingResult Map(Hl7Message message)
    {
        var msh = MessageTypes.Require(message, "ORU", "R01");
        var facilities = OrderFacilities.ForResult(msh);

        var context = new MappingContext(_options);
        var builder = new TransactionBuilder(_newId, context);
        var subject = MessageTypes.AddPatient(message, builder, context);

        DiagnosticReport? report = null;
        Identifier? filler = null;
        var obrDateTime = string.Empty;
        foreach (var segment in message.AllSegments)
        {
            switch (segment.Name)
            {
                case "OBR":
                    // There is no ServiceRequest in an ORU, so nothing references the ordering
                    // Practitioner. It is still sent so that the provider exists on the server.
                    if (PractitionerMapper.FirstProvider(segment.Field(16)) is { } xcn
                        && PractitionerMapper.Map(xcn, _options) is { } orderer)
                    {
                        builder.Add(orderer, orderer.Identifier.FirstOrDefault(), reuseIfSameIdentifier: true);
                    }

                    report = DiagnosticReportMapper.Map(segment, facilities, context);
                    report.Subject = subject;
                    filler = DiagnosticReportMapper.FillerIdentifier(report);
                    obrDateTime = segment.GetField(7);
                    builder.Add(report, filler);
                    break;

                case "OBX":
                    var observation = ObservationMapper.Map(segment, obrDateTime, context);
                    observation.Subject = subject;
                    if (ObservationMapper.ResultIdentifier(filler, segment) is { } id) observation.Identifier.Add(id);
                    var reference = builder.Add(observation, observation.Identifier.FirstOrDefault());
                    if (report is null) context.Warn($"OBX[{segment.GetField(1)}] comes before any OBR, so no DiagnosticReport lists it.");
                    else report.Result.Add(new ResourceReference(reference));
                    break;
            }
        }

        return new MappingResult(builder.Bundle, context.Warnings);
    }
}
