using System.Globalization;
using System.Text.RegularExpressions;
using Hl7.Fhir.Model;
using Hl7FhirBridge.Core.Mapping;

namespace Hl7FhirBridge.Core.Server;

/// <summary>
/// The result of one transaction entry. <see cref="ServerId"/> is "Type/id" and <see cref="Version"/> is the
/// version ID from <c>_history/N</c> (or the ETag), as the server spells it. HAPI uses 1, 2, 3 and Firely
/// uses GUIDs.
/// </summary>
public sealed record TransactionEntryResult(
    string ResourceType, string Method, int Status, string? ServerId, string? Version, string? Location)
{
    public bool Created => Status == 201;

    /// <summary>
    /// created (201), updated (200 on a PUT), existing (200 on a conditional POST that matched), or the
    /// bare status for anything else.
    /// </summary>
    public string Outcome => (Status, Method) switch
    {
        (201, _) => "created",
        (200, "PUT") => "updated",
        (200, _) => "existing",
        _ => Status.ToString(CultureInfo.InvariantCulture),
    };
}

public static partial class TransactionResponse
{
    /// <summary>
    /// Parses a transaction-response Bundle. Entries are matched to <paramref name="request"/> by position,
    /// as the FHIR spec requires, so the resource type and method are known even when the server sends no
    /// location.
    /// </summary>
    public static IReadOnlyList<TransactionEntryResult> Parse(Bundle response, Bundle? request = null)
    {
        if (response.Type is not Bundle.BundleType.TransactionResponse and not Bundle.BundleType.BatchResponse)
        {
            throw new FormatException($"Expected a transaction-response Bundle but got type '{response.Type}'.");
        }

        return response.Entry.Select((entry, i) =>
        {
            var sent = request is not null && i < request.Entry.Count ? request.Entry[i] : null;
            var location = entry.Response?.Location;
            var serverId = NormalizeLocation(location);
            var type = serverId?.Split('/')[0] ?? entry.Resource?.TypeName ?? sent?.Resource?.TypeName ?? "(unknown)";
            var method = sent?.Request?.Method?.ToString() ?? "?";
            var version = VersionFromLocation(location) ?? VersionFromETag(entry.Response?.Etag);
            return new TransactionEntryResult(type, method, ParseStatus(entry.Response?.Status), serverId, version, location);
        }).ToList();
    }

    /// <summary>"201 Created", "201" and "200 OK" all give the number. Anything unreadable gives 0.</summary>
    public static int ParseStatus(string? status)
    {
        var token = status?.Trim().Split(' ', 2)[0];
        return int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var code) ? code : 0;
    }

    /// <summary>
    /// Reduces a location to "Type/id". It accepts absolute URLs
    /// (<c>https://server.fire.ly/r4/Patient/abc/_history/1</c>), relative ones (<c>Patient/897760/_history/1</c>)
    /// and ones without a version (<c>Patient/897760</c>). Returns null when the location doesn't contain a
    /// Type/id pair.
    /// </summary>
    public static string? NormalizeLocation(string? location)
    {
        var segments = PathSegments(location);
        var history = Array.IndexOf(segments, "_history");
        var end = history >= 0 ? history : segments.Length; // Type and id come just before _history
        if (end < 2) return null;

        var type = segments[end - 2];
        var id = segments[end - 1];
        // Resource types start with an upper-case letter, so this rejects paths like "r4/abc".
        return type.Length > 0 && char.IsAsciiLetterUpper(type[0]) ? $"{type}/{id}" : null;
    }

    /// <summary>The N in <c>.../_history/N</c>, or null.</summary>
    public static string? VersionFromLocation(string? location)
    {
        var segments = PathSegments(location);
        var history = Array.IndexOf(segments, "_history");
        return history >= 0 && history + 1 < segments.Length ? segments[history + 1] : null;
    }

    /// <summary>The version in an ETag such as <c>W/"2"</c>, or null.</summary>
    public static string? VersionFromETag(string? etag)
    {
        if (string.IsNullOrWhiteSpace(etag)) return null;
        var value = etag.Trim();
        if (value.StartsWith("W/", StringComparison.Ordinal)) value = value[2..];
        value = value.Trim('"');
        return value.Length > 0 ? value : null;
    }

    private static string[] PathSegments(string? location)
    {
        if (string.IsNullOrWhiteSpace(location)) return [];
        var path = location.Trim();
        if (Uri.TryCreate(path, UriKind.Absolute, out var absolute)) path = absolute.AbsolutePath;
        return path.Split('?', '#')[0].Split('/', StringSplitOptions.RemoveEmptyEntries);
    }

    [GeneratedRegex(@"entry\[(\d+)\]")]
    private static partial Regex EntryIndex();

    /// <summary>
    /// Explains a 412 Precondition Failed, which a server returns when a conditional write's search matches
    /// more than one resource. It finds the entry from an issue's expression (<c>Bundle.entry[3]</c>), or from
    /// an identifier or search URL that the server quotes. Otherwise it lists every conditional entry.
    /// </summary>
    public static string DescribePreconditionFailure(Bundle request, IReadOnlyList<OutcomeIssue> issues)
    {
        // Firely also uses 412 when a conditional search matches nothing, for example a conditional
        // reference to a resource that doesn't exist. Claiming "more than one" would then be wrong.
        if (issues.Any(i => i.Message.Contains("matched no entries", StringComparison.OrdinalIgnoreCase)
                            || i.Message.Contains("no match", StringComparison.OrdinalIgnoreCase)))
        {
            return "a conditional search matched no resource";
        }

        // MatchedIdentifier is non-null only for an entry with a resource, so Resource is safe below.
        var conditional = request.Entry
            .Select((entry, index) => (entry, index, identifier: MatchedIdentifier(entry)))
            .Where(x => x.identifier is not null)
            .ToList();

        static string Describe(Bundle.EntryComponent entry, Identifier identifier) =>
            $"more than one {entry.Resource!.TypeName} matches identifier {identifier.System}|{identifier.Value}";

        foreach (var issue in issues)
        {
            foreach (var text in new[] { issue.Location, issue.Message })
            {
                if (text is null) continue;
                var m = EntryIndex().Match(text);
                if (m.Success && int.TryParse(m.Groups[1].Value, out var index))
                {
                    var hit = conditional.FirstOrDefault(x => x.index == index);
                    if (hit.identifier is not null) return Describe(hit.entry, hit.identifier);
                }
            }
        }

        foreach (var (entry, _, identifier) in conditional)
        {
            var query = IdentifierQuery.For(identifier!)!;
            var decoded = Uri.UnescapeDataString(query);
            if (issues.Any(i => (i.Message.Contains(identifier!.Value!, StringComparison.Ordinal)
                                 && i.Message.Contains(identifier.System!, StringComparison.Ordinal))
                                || i.Message.Contains(query, StringComparison.Ordinal)
                                || i.Message.Contains(decoded, StringComparison.Ordinal)))
            {
                return Describe(entry, identifier!);
            }
        }

        return conditional.Count == 0
            ? "a conditional write matched more than one resource"
            : "more than one resource matches the identifier of one of: " +
              string.Join("; ", conditional.Select(x => $"{x.entry.Resource!.TypeName} {x.identifier!.System}|{x.identifier.Value}"));
    }

    /// <summary>The identifier an entry's conditional write searches on, or null for a plain POST.</summary>
    private static Identifier? MatchedIdentifier(Bundle.EntryComponent entry)
    {
        var query = entry.Request?.IfNoneExist
                    ?? (entry.Request?.Url is { } url && url.Contains('?') ? url[(url.IndexOf('?') + 1)..] : null);
        if (query is null) return null;

        IEnumerable<Identifier> identifiers = entry.Resource switch
        {
            Patient r => r.Identifier,
            Practitioner r => r.Identifier,
            ServiceRequest r => r.Identifier,
            DiagnosticReport r => r.Identifier,
            Observation r => r.Identifier,
            _ => [],
        };
        return identifiers.FirstOrDefault(i => IdentifierQuery.For(i) == query);
    }
}
