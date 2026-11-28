using Hl7.Fhir.Model;

namespace Hl7FhirBridge.Core.Mapping;

public sealed record MappingResult(Bundle Bundle, IReadOnlyList<string> Warnings);

/// <summary>Picks the mapper for a message from MSH-9, and holds the steps the mappers share.</summary>
public static class MessageTypes
{
    /// <summary>Maps an ORU^R01 or ORM^O01 message. Any other type throws <see cref="ArgumentException"/>.</summary>
    public static MappingResult Map(Hl7Message message, MappingOptions? options = null, Func<Guid>? newId = null)
    {
        var (code, trigger) = TypeOf(message);
        return (code, trigger) switch
        {
            ("ORU", "R01") => new OruR01Mapper(options, newId).Map(message),
            ("ORM", "O01") => new OrmO01Mapper(options, newId).Map(message),
            _ => throw new ArgumentException(
                $"Unsupported message type '{message.MessageType}'. Supported: ORU^R01, ORM^O01.", nameof(message)),
        };
    }

    internal static Hl7Segment Require(Hl7Message message, string code, string trigger)
    {
        ArgumentNullException.ThrowIfNull(message);
        var msh = message.Segments("MSH").FirstOrDefault()
            ?? throw new ArgumentException("The message has no MSH segment.", nameof(message));
        if (TypeOf(message) != (code, trigger))
        {
            throw new ArgumentException($"Expected an {code}^{trigger} message but MSH-9 is '{message.MessageType}'.", nameof(message));
        }
        return msh;
    }

    private static (string Code, string Trigger) TypeOf(Hl7Message message)
    {
        var msh = message.Segments("MSH").FirstOrDefault();
        var type = msh?.Field(9).Repetitions.FirstOrDefault() ?? Hl7Repetition.Empty;
        return (type.GetComponent(1).Trim(), type.GetComponent(2).Trim());
    }

    /// <summary>Adds the Patient from the first PID and returns a reference to it, or null if there is no PID.</summary>
    internal static ResourceReference? AddPatient(Hl7Message message, TransactionBuilder builder, MappingContext context)
    {
        var pids = message.Segments("PID");
        if (pids.Count == 0)
        {
            context.Warn("No PID segment, so the resources have no subject.");
            return null;
        }
        if (pids.Count > 1) context.Warn($"{pids.Count} PID segments found. Only the first was mapped.");

        var patient = PatientMapper.Map(pids[0], context);
        return new ResourceReference(builder.Add(patient, patient.Identifier.FirstOrDefault(), reuseIfSameIdentifier: true));
    }
}
