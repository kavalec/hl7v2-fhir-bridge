using System.Globalization;
using Hl7.Fhir.Model;

namespace Hl7FhirBridge.Core.Server;

/// <summary>
/// The result of one transaction entry. <see cref="Status"/> is 201 when the server created the resource and
/// 200 when a conditional create matched an existing one. <see cref="ServerId"/> is "Type/id".
/// </summary>
public sealed record TransactionEntryResult(string ResourceType, int Status, string? ServerId, string? Location)
{
    public bool Created => Status == 201;
}

public static class TransactionResponse
{
    /// <summary>
    /// Parses a transaction-response Bundle. Entries are matched to <paramref name="request"/> by position,
    /// as the FHIR spec requires, so the resource type is known even when the server sends no location.
    /// </summary>
    public static IReadOnlyList<TransactionEntryResult> Parse(Bundle response, Bundle? request = null)
    {
        if (response.Type is not Bundle.BundleType.TransactionResponse and not Bundle.BundleType.BatchResponse)
        {
            throw new FormatException($"Expected a transaction-response Bundle but got type '{response.Type}'.");
        }

        return response.Entry.Select((entry, i) =>
        {
            var location = entry.Response?.Location;
            var serverId = NormalizeLocation(location);
            var type = serverId?.Split('/')[0]
                       ?? entry.Resource?.TypeName
                       ?? (request is not null && i < request.Entry.Count ? request.Entry[i].Resource?.TypeName : null)
                       ?? "(unknown)";
            return new TransactionEntryResult(type, ParseStatus(entry.Response?.Status), serverId, location);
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
        if (string.IsNullOrWhiteSpace(location)) return null;

        var path = location.Trim();
        if (Uri.TryCreate(path, UriKind.Absolute, out var absolute)) path = absolute.AbsolutePath;
        path = path.Split('?', '#')[0];

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var history = Array.IndexOf(segments, "_history");
        var end = history >= 0 ? history : segments.Length; // Type and id come just before _history
        if (end < 2) return null;

        var type = segments[end - 2];
        var id = segments[end - 1];
        // Resource types start with an upper-case letter, so this rejects paths like "r4/abc".
        return type.Length > 0 && char.IsAsciiLetterUpper(type[0]) ? $"{type}/{id}" : null;
    }
}
