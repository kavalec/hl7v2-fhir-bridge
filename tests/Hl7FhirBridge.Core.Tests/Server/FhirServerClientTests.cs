// FHIR model properties are nullable; asserts on chained members are fine to dereference here.
#nullable disable warnings

using System.Net;
using System.Text;
using Hl7.Fhir.Model;
using Hl7FhirBridge.Core.Mapping;
using Hl7FhirBridge.Core.Server;

namespace Hl7FhirBridge.Core.Tests.Server;

/// <summary>Answers every request with a canned response and keeps the requests for inspection.</summary>
internal sealed class StubHandler(HttpStatusCode status, string body, string mediaType = "application/fhir+json")
    : HttpMessageHandler
{
    public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add((request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)));
        return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) };
    }
}

public class TransactionResponseTests
{
    // Firely Server style: absolute locations, bare status codes.
    private const string AbsoluteResponse = """
        {
          "resourceType": "Bundle",
          "type": "transaction-response",
          "entry": [
            { "response": { "status": "201", "location": "https://server.fire.ly/r4/Patient/be643cf7/_history/a1975" } },
            { "response": { "status": "200", "location": "https://server.fire.ly/r4/DiagnosticReport/e58b42d5/_history/a94b" } }
          ]
        }
        """;

    // HAPI style: relative locations, status with reason phrase.
    private const string RelativeResponse = """
        {
          "resourceType": "Bundle",
          "type": "transaction-response",
          "entry": [
            { "response": { "status": "201 Created", "location": "Patient/897760/_history/1" } },
            { "response": { "status": "200 OK", "location": "Observation/897762/_history/3" } }
          ]
        }
        """;

    // The requests those responses answer, by position: a conditional POST, then a conditional PUT.
    private static Bundle Request(Resource first, Resource second) => new()
    {
        Type = Bundle.BundleType.Transaction,
        Entry =
        [
            new() { Resource = first, Request = new() { Method = Bundle.HTTPVerb.POST, Url = first.TypeName } },
            new() { Resource = second, Request = new() { Method = Bundle.HTTPVerb.PUT, Url = $"{second.TypeName}?identifier=x" } },
        ],
    };

    [Fact]
    public void AbsoluteLocations()
    {
        var results = TransactionResponse.Parse(FhirJson.Deserialize<Bundle>(AbsoluteResponse), Request(new Patient(), new DiagnosticReport()));

        Assert.Equal(
            [
                ("Patient", "POST", 201, "created", "Patient/be643cf7", "a1975"),
                ("DiagnosticReport", "PUT", 200, "updated", "DiagnosticReport/e58b42d5", "a94b"),
            ],
            results.Select(r => (r.ResourceType, r.Method, r.Status, r.Outcome, r.ServerId, r.Version)));
    }

    [Fact]
    public void RelativeLocations()
    {
        var results = TransactionResponse.Parse(FhirJson.Deserialize<Bundle>(RelativeResponse), Request(new Patient(), new Observation()));

        Assert.Equal(
            [("Patient", 201, "created", "Patient/897760", "1"), ("Observation", 200, "updated", "Observation/897762", "3")],
            results.Select(r => (r.ResourceType, r.Status, r.Outcome, r.ServerId, r.Version)));
    }

    [Fact]
    public void Outcome_PostThatMatched_IsExistingNotUpdated()
    {
        // A conditional POST that matches leaves the resource alone, so "updated" would be wrong.
        var response = FhirJson.Deserialize<Bundle>("""
            { "resourceType": "Bundle", "type": "transaction-response",
              "entry": [ { "response": { "status": "200 OK", "location": "Patient/1/_history/4" } } ] }
            """);
        var request = new Bundle { Type = Bundle.BundleType.Transaction,
            Entry = [new() { Resource = new Patient(), Request = new() { Method = Bundle.HTTPVerb.POST, Url = "Patient" } }] };

        var result = TransactionResponse.Parse(response, request).Single();
        Assert.Equal(("existing", "4"), (result.Outcome, result.Version));
    }

    [Fact]
    public void Version_FallsBackToETag()
    {
        var response = FhirJson.Deserialize<Bundle>("""
            { "resourceType": "Bundle", "type": "transaction-response",
              "entry": [ { "response": { "status": "200", "location": "Observation/9", "etag": "W/\"7\"" } } ] }
            """);

        Assert.Equal("7", TransactionResponse.Parse(response).Single().Version);
    }

    [Theory]
    [InlineData("https://server.fire.ly/r4/Patient/abc/_history/a19752e8-9c63", "a19752e8-9c63")]
    [InlineData("Patient/897760/_history/2", "2")]
    [InlineData("Patient/897760", null)]
    [InlineData(null, null)]
    public void VersionFromLocation(string? location, string? expected) =>
        Assert.Equal(expected, TransactionResponse.VersionFromLocation(location));

    [Theory]
    [InlineData("W/\"2\"", "2")]
    [InlineData("\"abc\"", "abc")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void VersionFromETag(string? etag, string? expected) =>
        Assert.Equal(expected, TransactionResponse.VersionFromETag(etag));

    [Fact]
    public void MissingLocation_TakesTypeFromRequestByPosition()
    {
        var response = FhirJson.Deserialize<Bundle>("""
            { "resourceType": "Bundle", "type": "transaction-response", "entry": [ { "response": { "status": "200" } } ] }
            """);
        var request = new Bundle { Type = Bundle.BundleType.Transaction, Entry = [new() { Resource = new Practitioner() }] };

        var result = TransactionResponse.Parse(response, request).Single();
        Assert.Equal(("Practitioner", 200, (string)null), (result.ResourceType, result.Status, result.ServerId));
    }

    [Fact]
    public void NotATransactionResponse_Throws()
    {
        Assert.Throws<FormatException>(() => TransactionResponse.Parse(new Bundle { Type = Bundle.BundleType.Searchset }));
    }

    [Theory]
    [InlineData("https://server.fire.ly/r4/Patient/abc/_history/1", "Patient/abc")]
    [InlineData("https://server.fire.ly/r4/Patient/abc", "Patient/abc")]
    [InlineData("http://localhost:8080/fhir/Observation/9/_history/2?x=1", "Observation/9")]
    [InlineData("Patient/897760/_history/1", "Patient/897760")]
    [InlineData("Patient/897760", "Patient/897760")]
    [InlineData("/baseR4/Patient/897760", "Patient/897760")]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("https://server.fire.ly/r4", null)]
    public void NormalizeLocation(string? location, string? expected) =>
        Assert.Equal(expected, TransactionResponse.NormalizeLocation(location));

    [Theory]
    [InlineData("201 Created", 201)]
    [InlineData("201", 201)]
    [InlineData(" 200 OK ", 200)]
    [InlineData("weird", 0)]
    [InlineData(null, 0)]
    public void ParseStatus(string? status, int expected) => Assert.Equal(expected, TransactionResponse.ParseStatus(status));
}

public class FhirServerClientTests
{
    private static Bundle Transaction() => new OruR01Mapper().Map(
        Hl7Message.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", "oru_r01_cbc_abnormal.hl7")))).Bundle;

    private static FhirServerClient Client(StubHandler handler, string baseUrl = "https://fhir.example/r4") =>
        new(new HttpClient(handler), new Uri(baseUrl));

    [Fact]
    public async System.Threading.Tasks.Task Post_SendsFhirJsonToBase_AndParsesResults()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """
            { "resourceType": "Bundle", "type": "transaction-response",
              "entry": [ { "response": { "status": "201 Created", "location": "Patient/1/_history/1" } } ] }
            """);

        var results = await Client(handler, "https://fhir.example/r4/").PostTransactionAsync(Transaction());

        var (request, body) = handler.Requests.Single();
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://fhir.example/r4", request.RequestUri.AbsoluteUri);
        Assert.Equal("application/fhir+json", request.Content.Headers.ContentType.MediaType);
        Assert.Contains("application/fhir+json", request.Headers.Accept.ToString());
        Assert.Contains("\"type\":\"transaction\"", body);
        Assert.Equal("Patient/1", results.Single().ServerId);
    }

    [Fact]
    public async System.Threading.Tasks.Task Post_ErrorWithOperationOutcome_ThrowsWithReadableIssues()
    {
        var handler = new StubHandler(HttpStatusCode.InternalServerError, """
            { "resourceType": "OperationOutcome", "issue": [
              { "severity": "error", "code": "processing", "diagnostics": "HAPI-0389: Failed to call access method" },
              { "severity": "error", "code": "not-found", "details": { "text": "Unknown reference" }, "expression": ["Bundle.entry[1]"] } ] }
            """);

        var ex = await Assert.ThrowsAsync<FhirServerException>(() => Client(handler).PostTransactionAsync(Transaction()));

        Assert.Equal(500, ex.StatusCode);
        Assert.Equal(
            ["error [processing] HAPI-0389: Failed to call access method", "error [not-found] Unknown reference (at Bundle.entry[1])"],
            ex.Issues.Select(i => i.ToString()));
        Assert.Contains("HTTP 500:", ex.Message);
        Assert.Contains("HAPI-0389", ex.Message);
    }

    // A 412 as a server sends it when a conditional write's search matches more than one resource.
    private const string PreconditionFailed = """
        { "resourceType": "OperationOutcome", "issue": [
          { "severity": "error", "code": "conflict", "diagnostics": "Multiple resources match this search", "expression": ["Bundle.entry[0]"] } ] }
        """;

    [Fact]
    public async System.Threading.Tasks.Task Post_412_NamesTheTypeAndIdentifierFromTheEntryIndex()
    {
        var handler = new StubHandler(HttpStatusCode.PreconditionFailed, PreconditionFailed);

        var ex = await Assert.ThrowsAsync<FhirServerException>(() => Client(handler).PostTransactionAsync(Transaction()));

        // Entry 0 is the Patient, a conditional create on its MRN.
        Assert.Equal(412, ex.StatusCode);
        Assert.StartsWith(
            "HTTP 412: more than one Patient matches identifier urn:hl7v2:assigning-authority:SYNTH_HOSP|200789.",
            ex.Message);
        Assert.Contains("Multiple resources match this search", ex.Message);
    }

    [Fact]
    public void Describe412_FindsEntryFromQuotedSearch()
    {
        // No entry index, but the server quotes the search it ran.
        var issues = new[] { new OutcomeIssue("error", "conflict",
            "Found 2 matches for Patient?identifier=urn:hl7v2:assigning-authority:SYNTH_HOSP|200789", null) };

        Assert.Equal("more than one Patient matches identifier urn:hl7v2:assigning-authority:SYNTH_HOSP|200789",
            TransactionResponse.DescribePreconditionFailure(Transaction(), issues));
    }

    [Fact]
    public void Describe412_FindsConditionalPostToo()
    {
        var issues = new[] { new OutcomeIssue("error", "duplicate", "x", "Bundle.entry[1]") };

        Assert.Equal("more than one Practitioner matches identifier http://hl7.org/fhir/sid/us-npi|1234567893",
            TransactionResponse.DescribePreconditionFailure(Transaction(), issues));
    }

    [Fact]
    public async System.Threading.Tasks.Task Post_412_NoMatch_DoesNotClaimMultipleMatches()
    {
        // Firely's real answer when a conditional search matches nothing.
        var handler = new StubHandler(HttpStatusCode.PreconditionFailed, """
            { "resourceType": "OperationOutcome", "issue": [
              { "severity": "error", "code": "invalid",
                "details": { "coding": [ { "system": "http://hl7.org/fhir/dotnet-api-operation-outcome", "code": "5002" } ],
                             "text": "The search criteria matched no entries." } } ] }
            """);

        var ex = await Assert.ThrowsAsync<FhirServerException>(() => Client(handler).PostTransactionAsync(Transaction()));

        Assert.StartsWith("HTTP 412: a conditional search matched no resource.", ex.Message);
        Assert.DoesNotContain("more than one", ex.Message);
        Assert.Contains("The search criteria matched no entries.", ex.Message);
    }

    [Fact]
    public void Describe412_UnidentifiableEntry_ListsCandidates()
    {
        var issues = new[] { new OutcomeIssue("error", "conflict", "Precondition failed", null) };

        var message = TransactionResponse.DescribePreconditionFailure(Transaction(), issues);

        // Only the conditional creates (Patient, Practitioner) can match more than one. Writes by ID can't.
        Assert.Equal(
            "more than one resource matches the identifier of one of: " +
            "Patient urn:hl7v2:assigning-authority:SYNTH_HOSP|200789; Practitioner http://hl7.org/fhir/sid/us-npi|1234567893",
            message);
    }

    [Fact]
    public async System.Threading.Tasks.Task Post_ErrorWithoutFhirBody_ThrowsWithRawBody()
    {
        var handler = new StubHandler(HttpStatusCode.BadGateway, "<html>Bad gateway</html>", "text/html");

        var ex = await Assert.ThrowsAsync<FhirServerException>(() => Client(handler).PostTransactionAsync(Transaction()));

        Assert.Equal(502, ex.StatusCode);
        Assert.Empty(ex.Issues);
        Assert.Contains("Bad gateway", ex.Message);
    }

    [Fact]
    public async System.Threading.Tasks.Task Post_RejectsNonTransactionBundle()
    {
        var handler = new StubHandler(HttpStatusCode.OK, "{}");
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Client(handler).PostTransactionAsync(new Bundle { Type = Bundle.BundleType.Collection }));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async System.Threading.Tasks.Task Validate_CountsErrorsAndWarnings()
    {
        var handler = new StubHandler(HttpStatusCode.BadRequest, """
            { "resourceType": "OperationOutcome", "issue": [
              { "severity": "fatal", "code": "structure", "diagnostics": "Broken" },
              { "severity": "error", "code": "required", "diagnostics": "Observation.code: minimum required = 1" },
              { "severity": "warning", "code": "business-rule", "diagnostics": "dom-6" },
              { "severity": "information", "code": "informational", "diagnostics": "ok" } ] }
            """);

        var report = await Client(handler).ValidateAsync(Transaction());

        Assert.Equal("https://fhir.example/r4/Bundle/$validate", handler.Requests.Single().Request.RequestUri.AbsoluteUri);
        Assert.Equal((2, 1, false), (report.Errors, report.Warnings, report.IsValid));
        Assert.Equal(4, report.Issues.Count);
    }

    [Fact]
    public async System.Threading.Tasks.Task Validate_NonFhirError_Throws()
    {
        var handler = new StubHandler(HttpStatusCode.NotFound, "Not found", "text/plain");
        var ex = await Assert.ThrowsAsync<FhirServerException>(() => Client(handler).ValidateAsync(Transaction()));
        Assert.Equal(404, ex.StatusCode);
    }
}

public class FhirServerSettingsTests
{
    [Theory]
    [InlineData("https://cli.example/fhir", "https://env.example/fhir", "https://json.example/fhir", "https://cli.example/fhir")]
    [InlineData(null, "https://env.example/fhir", "https://json.example/fhir", "https://env.example/fhir")]
    [InlineData("", " ", "https://json.example/fhir", "https://json.example/fhir")]
    [InlineData(null, null, null, FhirServerSettings.DefaultBaseUrl)]
    public void Precedence_CliThenEnvThenConfigThenDefault(string? cli, string? env, string? json, string expected) =>
        Assert.Equal(new Uri(expected), FhirServerSettings.Resolve(cli, env, json));

    [Theory]
    [InlineData("not a url")]
    [InlineData("ftp://fhir.example")]
    [InlineData("fhir.example/r4")]
    public void InvalidUrl_ThrowsNamingTheSource(string cli)
    {
        var ex = Assert.Throws<ArgumentException>(() => FhirServerSettings.Resolve(cli, null, null));
        Assert.Contains("--server", ex.Message);
    }
}
