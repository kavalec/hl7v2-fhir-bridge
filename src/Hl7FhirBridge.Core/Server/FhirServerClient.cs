using System.Net.Http.Headers;
using System.Text;
using Hl7.Fhir.Model;
using Hl7FhirBridge.Core.Mapping;

namespace Hl7FhirBridge.Core.Server;

public sealed record ValidationReport(int Errors, int Warnings, IReadOnlyList<OutcomeIssue> Issues)
{
    public bool IsValid => Errors == 0;
}

/// <summary>
/// Posts transaction Bundles to a FHIR R4 server and runs <c>$validate</c>. It talks to the server with
/// <see cref="HttpClient"/> and <c>application/fhir+json</c>, so tests can supply their own handler.
/// </summary>
public sealed class FhirServerClient
{
    private const string FhirJsonMediaType = "application/fhir+json";

    private readonly HttpClient _http;

    public Uri BaseUrl { get; }

    public FhirServerClient(HttpClient http, Uri baseUrl)
    {
        _http = http;
        // A trailing slash makes relative paths such as "Bundle/$validate" resolve under the base, not beside it.
        BaseUrl = new Uri(baseUrl.AbsoluteUri.TrimEnd('/') + "/");
    }

    /// <summary>
    /// Posts <paramref name="bundle"/> to the base URL as a transaction and returns one result per entry.
    /// Throws <see cref="FhirServerException"/> with the server's OperationOutcome issues if it is rejected.
    /// </summary>
    public async Task<IReadOnlyList<TransactionEntryResult>> PostTransactionAsync(Bundle bundle, CancellationToken ct = default)
    {
        if (bundle.Type != Bundle.BundleType.Transaction)
        {
            throw new ArgumentException($"Expected a transaction Bundle but got type '{bundle.Type}'.", nameof(bundle));
        }

        // The transaction endpoint is the base itself, without a trailing slash.
        var (status, body, resource) = await SendAsync(new Uri(BaseUrl.AbsoluteUri.TrimEnd('/')), bundle, ct);

        if (status is < 200 or > 299 || resource is not Bundle response)
        {
            var issues = OutcomeIssue.From(resource as OperationOutcome);
            // 412: a conditional write's identifier search matched more than one resource.
            var summary = status == 412 ? TransactionResponse.DescribePreconditionFailure(bundle, issues) : null;
            throw new FhirServerException(status, issues, body, summary);
        }

        return TransactionResponse.Parse(response, bundle);
    }

    /// <summary>
    /// Runs <c>POST [base]/Bundle/$validate</c>. Fatal issues count as errors. A server answers an invalid
    /// resource with 4xx and an OperationOutcome, which is a normal result here. An error status without
    /// an OperationOutcome throws <see cref="FhirServerException"/>.
    /// </summary>
    public async Task<ValidationReport> ValidateAsync(Bundle bundle, CancellationToken ct = default)
    {
        var (status, body, resource) = await SendAsync(new Uri(BaseUrl, "Bundle/$validate"), bundle, ct);

        if (resource is not OperationOutcome outcome)
        {
            throw new FhirServerException(status, [], body);
        }

        var issues = OutcomeIssue.From(outcome);
        return new ValidationReport(issues.Count(i => i.IsError), issues.Count(i => i.IsWarning), issues);
    }

    /// <summary>Reads <c>[base]/Type/id</c>. Throws <see cref="FhirServerException"/> if the read fails.</summary>
    public async Task<T> ReadAsync<T>(string typeAndId, CancellationToken ct = default) where T : Resource
    {
        var (status, body, resource) = await SendAsync(new Uri(BaseUrl, typeAndId), null, ct);
        return status is >= 200 and <= 299 && resource is T result
            ? result
            : throw new FhirServerException(status, OutcomeIssue.From(resource as OperationOutcome), body);
    }

    /// <summary>
    /// The number of versions of <c>Type/id</c>, from <c>[base]/Type/id/_history</c>. Version IDs aren't
    /// always numbers (Firely uses GUIDs), so the count is the portable way to say "version 2".
    /// </summary>
    public async Task<int> VersionCountAsync(string typeAndId, CancellationToken ct = default)
    {
        var history = await ReadAsync<Bundle>($"{typeAndId}/_history", ct);
        return history.Total ?? history.Entry.Count;
    }

    private async Task<(int Status, string Body, Resource? Resource)> SendAsync(Uri uri, Resource? resource, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(resource is null ? HttpMethod.Get : HttpMethod.Post, uri);
        if (resource is not null)
        {
            request.Content = new StringContent(FhirJson.Serialize(resource, pretty: false), Encoding.UTF8, FhirJsonMediaType);
        }
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(FhirJsonMediaType));

        using var response = await _http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        return ((int)response.StatusCode, body, FhirJson.TryDeserializeLenient(body));
    }
}
