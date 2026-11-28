namespace Hl7FhirBridge.Core.Mapping;

public sealed class MappingOptions
{
    /// <summary>
    /// Zone applied to v2 timestamps that carry a time but no offset. Defaults to America/New_York.
    /// </summary>
    public TimeZoneInfo DefaultTimeZone { get; init; } = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    /// <summary>
    /// Assigning authority (CX.4 / EI.2 namespace ID) to identifier system URI. Authorities that are not
    /// listed fall back to <c>urn:hl7v2:assigning-authority:&lt;name&gt;</c>.
    /// </summary>
    public IReadOnlyDictionary<string, string> AssigningAuthoritySystems { get; init; } =
        new Dictionary<string, string>();

    internal string? IdentifierSystemFor(string assigningAuthority)
    {
        var name = assigningAuthority.Trim();
        if (name.Length == 0) return null;
        return AssigningAuthoritySystems.TryGetValue(name, out var system)
            ? system
            : "urn:hl7v2:assigning-authority:" + name;
    }
}

/// <summary>Options plus the warnings collected while mapping one message.</summary>
public sealed class MappingContext(MappingOptions? options = null)
{
    private readonly List<string> _warnings = [];

    public MappingOptions Options { get; } = options ?? new MappingOptions();

    public IReadOnlyList<string> Warnings => _warnings;

    public void Warn(string message) => _warnings.Add(message);
}
