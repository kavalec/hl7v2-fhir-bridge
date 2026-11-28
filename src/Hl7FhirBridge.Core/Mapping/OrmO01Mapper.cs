using Hl7.Fhir.Model;

namespace Hl7FhirBridge.Core.Mapping;

/// <summary>
/// ORM^O01 to a FHIR transaction Bundle: a Patient (from the first PID), and for each ORC + OBR order the
/// requesting Practitioner and a ServiceRequest. Every entry is a conditional create.
/// </summary>
public sealed class OrmO01Mapper(MappingOptions? options = null, Func<Guid>? newId = null)
{
    private readonly MappingOptions _options = options ?? new MappingOptions();
    private readonly Func<Guid> _newId = newId ?? Guid.NewGuid;

    public MappingResult Map(Hl7Message message)
    {
        var msh = MessageTypes.Require(message, "ORM", "O01");
        var facilities = OrderFacilities.ForOrder(msh);

        var context = new MappingContext(_options);
        var builder = new TransactionBuilder(_newId, context);
        var subject = MessageTypes.AddPatient(message, builder, context);

        Hl7Segment? orc = null;
        var orders = 0;
        foreach (var segment in message.AllSegments)
        {
            switch (segment.Name)
            {
                case "ORC":
                    if (orc is not null) context.Warn($"ORC '{orc.GetField(2)}' has no OBR, so it was not mapped.");
                    orc = segment;
                    break;

                case "OBR":
                    if (orc is null) context.Warn($"OBR[{segment.GetField(1)}] has no ORC before it. Mapped from OBR alone.");

                    var request = ServiceRequestMapper.Map(orc, segment, facilities, context);
                    // Null only without a PID. That is warned already, and FHIR validation rejects it.
                    request.Subject = subject!;

                    if (ServiceRequestMapper.OrderingProvider(orc, segment) is { } xcn
                        && PractitionerMapper.Map(xcn, _options) is { } requester)
                    {
                        var url = builder.Add(requester, requester.Identifier.FirstOrDefault(), reuseIfSameIdentifier: true);
                        request.Requester = new ResourceReference(url);
                    }

                    builder.Add(request, ServiceRequestMapper.PlacerIdentifier(request));
                    orders++;
                    orc = null;
                    break;
            }
        }

        if (orc is not null) context.Warn($"ORC '{orc.GetField(2)}' has no OBR, so it was not mapped.");
        if (orders == 0) context.Warn("No OBR segment, so the Bundle has no ServiceRequest.");

        return new MappingResult(builder.Bundle, context.Warnings);
    }
}
