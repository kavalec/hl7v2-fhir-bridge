using Hl7.Fhir.Model;

namespace Hl7FhirBridge.Core.Mapping;

public sealed record OruR01MappingResult(Bundle Bundle, IReadOnlyList<string> Warnings);

/// <summary>
/// ORU^R01 to a FHIR transaction Bundle: one Patient (from the first PID), one DiagnosticReport per OBR,
/// and one Observation per OBX. Each OBX belongs to the OBR before it. References use the entries'
/// <c>urn:uuid</c> fullUrls, so the server resolves them when it processes the transaction.
/// </summary>
public sealed class OruR01Mapper(MappingOptions? options = null, Func<Guid>? newId = null)
{
    private readonly MappingOptions _options = options ?? new MappingOptions();
    private readonly Func<Guid> _newId = newId ?? Guid.NewGuid;

    public OruR01MappingResult Map(Hl7Message message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var msh = message.Segments("MSH").FirstOrDefault()
            ?? throw new ArgumentException("The message has no MSH segment.", nameof(message));
        var type = msh.Field(9).Repetitions.FirstOrDefault() ?? Hl7Repetition.Empty;
        if (type.GetComponent(1) != "ORU" || type.GetComponent(2) != "R01")
        {
            throw new ArgumentException($"Expected an ORU^R01 message but MSH-9 is '{message.MessageType}'.", nameof(message));
        }

        var context = new MappingContext(_options);
        var bundle = new Bundle { Type = Bundle.BundleType.Transaction };

        var pids = message.Segments("PID");
        ResourceReference? subject = null;
        if (pids.Count == 0)
        {
            context.Warn("No PID segment, so the resources have no subject.");
        }
        else
        {
            if (pids.Count > 1) context.Warn($"{pids.Count} PID segments found. Only the first was mapped.");
            subject = new ResourceReference(Add(bundle, PatientMapper.Map(pids[0], context)));
        }

        DiagnosticReport? report = null;
        var obrDateTime = string.Empty;
        foreach (var segment in message.AllSegments)
        {
            switch (segment.Name)
            {
                case "OBR":
                    report = DiagnosticReportMapper.Map(segment, msh, context);
                    report.Subject = subject;
                    obrDateTime = segment.GetField(7);
                    Add(bundle, report);
                    break;

                case "OBX":
                    var observation = ObservationMapper.Map(segment, obrDateTime, context);
                    observation.Subject = subject;
                    var fullUrl = Add(bundle, observation);
                    if (report is null) context.Warn($"OBX[{segment.GetField(1)}] comes before any OBR, so no DiagnosticReport lists it.");
                    else report.Result.Add(new ResourceReference(fullUrl));
                    break;
            }
        }

        return new OruR01MappingResult(bundle, context.Warnings);
    }

    /// <summary>Adds a POST entry and returns its fullUrl.</summary>
    private string Add(Bundle bundle, Resource resource)
    {
        var fullUrl = $"urn:uuid:{_newId()}";
        bundle.Entry.Add(new Bundle.EntryComponent
        {
            FullUrl = fullUrl,
            Resource = resource,
            Request = new Bundle.RequestComponent { Method = Bundle.HTTPVerb.POST, Url = resource.TypeName },
        });
        return fullUrl;
    }
}
