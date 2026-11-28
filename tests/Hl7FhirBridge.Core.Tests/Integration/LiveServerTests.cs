using Hl7FhirBridge.Core.Mapping;
using Hl7FhirBridge.Core.Server;

namespace Hl7FhirBridge.Core.Tests.Integration;

/// <summary>
/// A test that runs only when FHIR_INTEGRATION=1, so CI never depends on a public server.
/// Filter with <c>dotnet test --filter Category=Integration</c>.
/// </summary>
public sealed class IntegrationFactAttribute : FactAttribute
{
    public const string Variable = "FHIR_INTEGRATION";

    public IntegrationFactAttribute()
    {
        if (Environment.GetEnvironmentVariable(Variable) != "1")
        {
            Skip = $"Integration test: set {Variable}=1 to run against a live FHIR server.";
        }
    }
}

[Trait("Category", "Integration")]
public class LiveServerTests
{
    [IntegrationFact]
    public async System.Threading.Tasks.Task PostingCbcTwice_SecondPostCreatesNothing()
    {
        var baseUrl = FhirServerSettings.Resolve(null, Environment.GetEnvironmentVariable(FhirServerSettings.EnvironmentVariable), null);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var client = new FhirServerClient(http, baseUrl);
        var message = Hl7Message.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", "oru_r01_cbc_abnormal.hl7")));

        // Fresh fullUrls on each post, as in real use. Conditional create must still match on identifiers.
        var first = await client.PostTransactionAsync(new OruR01Mapper().Map(message).Bundle);
        var second = await client.PostTransactionAsync(new OruR01Mapper().Map(message).Bundle);

        Assert.All(first, r => Assert.Contains(r.Status, new[] { 200, 201 }));
        Assert.All(second, r => Assert.Equal(200, r.Status));
        Assert.Equal(first.Select(r => r.ServerId), second.Select(r => r.ServerId));
    }
}
