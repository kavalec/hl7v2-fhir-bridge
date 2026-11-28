using Hl7.Fhir.Model;

namespace Hl7FhirBridge.Core.Mapping;

/// <summary>How a resource type is written in a transaction.</summary>
public enum WriteMode
{
    /// <summary>
    /// <c>POST &lt;Type&gt;</c> with <c>ifNoneExist</c>. Creates the resource once and leaves an existing one
    /// unchanged. Used for Patient and Practitioner, because the lab is not the source of truth for
    /// demographics.
    /// </summary>
    CreateIfNoneExist,

    /// <summary>
    /// <c>PUT &lt;Type&gt;/&lt;id&gt;</c>, where the ID comes from the identifier (<see cref="DeterministicId"/>).
    /// The first post creates the resource and later ones replace it, so a corrected result overwrites the
    /// original. Used for the clinical resources the message is the source of truth for.
    /// </summary>
    /// <remarks>
    /// <c>PUT Type?identifier=...</c> (conditional update) would do the same without client-chosen IDs, but
    /// Firely Server doesn't rewrite <c>urn:uuid</c> references that point at conditional-update entries. A
    /// DiagnosticReport's <c>result</c> would be saved with dead links. With a known ID, references are plain
    /// <c>Type/id</c> and the server has nothing to resolve.
    /// </remarks>
    UpdateById,
}

public static class WriteStrategy
{
    public static WriteMode For(string resourceType) =>
        resourceType switch
        {
            "Observation" or "DiagnosticReport" or "ServiceRequest" => WriteMode.UpdateById,
            _ => WriteMode.CreateIfNoneExist,
        };
}

/// <summary>
/// Builds a transaction Bundle. The write mode comes from <see cref="WriteStrategy"/>, and every write is keyed
/// on an identifier, so posting the same message twice creates nothing new. <see cref="Add"/> returns the
/// reference other resources should use: the <c>urn:uuid</c> fullUrl for a POST, or <c>Type/id</c> for a PUT.
/// </summary>
public sealed class TransactionBuilder(Func<Guid> newId, MappingContext context)
{
    // Identifier query per resource type, mapped to the reference of the entry that uses it.
    private readonly Dictionary<(string Type, string Query), string> _byQuery = [];

    public Bundle Bundle { get; } = new() { Type = Bundle.BundleType.Transaction };

    /// <summary>
    /// Adds <paramref name="resource"/> and returns the reference string to use for it. The write is keyed
    /// on <paramref name="matchOn"/>. With <paramref name="reuseIfSameIdentifier"/>, a second resource of the
    /// same type and identifier isn't added, and the first one's reference is returned. Use this for shared
    /// resources such as a Practitioner who orders several tests.
    /// </summary>
    public string Add(Resource resource, Identifier? matchOn, bool reuseIfSameIdentifier = false)
    {
        var type = resource.TypeName;
        var query = matchOn is null ? null : IdentifierQuery.For(matchOn);

        if (query is not null && _byQuery.TryGetValue((type, query), out var existing))
        {
            if (reuseIfSameIdentifier) return existing;

            // The same identifier twice would give the same ID (PUT) or two identical conditional creates
            // (POST), and most servers reject either in one transaction.
            context.Warn($"Two {type} resources share identifier {matchOn!.System}|{matchOn.Value}. " +
                         "The second is a plain POST, so it is created again on every post.");
            query = null;
        }
        else if (query is null)
        {
            context.Warn($"{type} has no identifier with both a system and a value, so it is a plain POST " +
                         "and a new copy is created on every post.");
        }

        string fullUrl, reference;
        Bundle.RequestComponent request;
        if (query is not null && WriteStrategy.For(type) == WriteMode.UpdateById)
        {
            resource.Id = DeterministicId.For(type, matchOn!);
            fullUrl = $"urn:uuid:{resource.Id}";
            reference = $"{type}/{resource.Id}";
            request = new() { Method = Bundle.HTTPVerb.PUT, Url = reference };
        }
        else
        {
            fullUrl = $"urn:uuid:{newId()}";
            reference = fullUrl;
            request = new() { Method = Bundle.HTTPVerb.POST, Url = type, IfNoneExist = query };
        }

        Bundle.Entry.Add(new Bundle.EntryComponent { FullUrl = fullUrl, Resource = resource, Request = request });
        if (query is not null) _byQuery[(type, query)] = reference;
        return reference;
    }
}
