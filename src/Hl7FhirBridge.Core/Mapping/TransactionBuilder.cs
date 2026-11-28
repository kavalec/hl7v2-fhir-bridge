using Hl7.Fhir.Model;

namespace Hl7FhirBridge.Core.Mapping;

/// <summary>
/// Builds a transaction Bundle of conditional creates. Each entry is <c>POST &lt;Type&gt;</c> with a
/// <c>urn:uuid</c> fullUrl and <c>ifNoneExist</c> on an identifier, so posting the same message twice
/// matches the existing resources and doesn't create duplicates.
/// </summary>
public sealed class TransactionBuilder(Func<Guid> newId, MappingContext context)
{
    // ifNoneExist query per resource type, mapped to the fullUrl of the entry that uses it.
    private readonly Dictionary<(string Type, string Query), string> _byQuery = [];

    public Bundle Bundle { get; } = new() { Type = Bundle.BundleType.Transaction };

    /// <summary>
    /// Adds <paramref name="resource"/> and returns its fullUrl. <paramref name="matchOn"/> becomes
    /// <c>ifNoneExist</c>. With <paramref name="reuseIfSameIdentifier"/>, a second resource of the same type
    /// and identifier isn't added, and the first one's fullUrl is returned. Use this for shared resources
    /// such as a Practitioner who orders several tests.
    /// </summary>
    public string Add(Resource resource, Identifier? matchOn, bool reuseIfSameIdentifier = false)
    {
        var type = resource.TypeName;
        var query = matchOn is null ? null : ConditionalCreate.IfNoneExist(matchOn);

        if (query is not null && _byQuery.TryGetValue((type, query), out var existing))
        {
            if (reuseIfSameIdentifier) return existing;

            context.Warn($"Two {type} resources share identifier {matchOn!.System}|{matchOn.Value}. " +
                         "The second is created without ifNoneExist, so it is created again on every post.");
            query = null;
        }
        else if (query is null)
        {
            context.Warn($"{type} has no identifier with both a system and a value, so it has no ifNoneExist " +
                         "and a new copy is created on every post.");
        }

        var fullUrl = $"urn:uuid:{newId()}";
        Bundle.Entry.Add(new Bundle.EntryComponent
        {
            FullUrl = fullUrl,
            Resource = resource,
            Request = new Bundle.RequestComponent { Method = Bundle.HTTPVerb.POST, Url = type, IfNoneExist = query },
        });
        if (query is not null) _byQuery[(type, query)] = fullUrl;
        return fullUrl;
    }
}
