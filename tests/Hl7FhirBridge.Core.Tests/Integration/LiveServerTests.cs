// FHIR model properties are nullable; asserts on chained members are fine to dereference here.
#nullable disable warnings

using Hl7.Fhir.Model;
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
    private const string HemoglobinLoinc = "718-7";

    /// <summary>
    /// One test run's copy of the CBC samples. The MRN, filler number and NPI get a unique value, so
    /// resources left on the public server by earlier runs or other people can't match, and can't cause a
    /// 412 (more than one match).
    /// </summary>
    private sealed class UniqueRun
    {
        private readonly string _suffix = Guid.NewGuid().ToString("N")[..12];
        private readonly string _npi = Random.Shared.NextInt64(1_000_000_000, 9_999_999_999).ToString();

        public Bundle Map(string sample)
        {
            var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", sample))
                .Replace("200789^", $"200789-{_suffix}^")   // PID-3 MRN
                .Replace("|LAB5002|", $"|LAB5002-{_suffix}|") // OBR-3 / ORC-3 filler number
                .Replace("1234567893^", $"{_npi}^");         // ORC-12 / OBR-16 NPI
            return new OruR01Mapper().Map(Hl7Message.Parse(text)).Bundle;
        }
    }

    private static FhirServerClient Client(HttpClient http) =>
        new(http, FhirServerSettings.Resolve(null, Environment.GetEnvironmentVariable(FhirServerSettings.EnvironmentVariable), null));

    private static int IndexOfHemoglobin(Bundle bundle) =>
        bundle.Entry.FindIndex(e => e.Resource is Observation o && o.Code.Coding.Any(c => c.Code == HemoglobinLoinc));

    [IntegrationFact]
    public async System.Threading.Tasks.Task PostingSameMessageTwice_CreatesNothingTheSecondTime()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var client = Client(http);
        var run = new UniqueRun();

        // Fresh fullUrls on each post, as in real use. The writes must still match on identifiers.
        var first = await client.PostTransactionAsync(run.Map("oru_r01_cbc_abnormal.hl7"));
        var second = await client.PostTransactionAsync(run.Map("oru_r01_cbc_abnormal.hl7"));

        Assert.All(first, r => Assert.Equal(201, r.Status));
        Assert.All(second, r => Assert.Equal(200, r.Status));
        Assert.Equal(first.Select(r => r.ServerId), second.Select(r => r.ServerId));
        Assert.Equal(
            ["existing", "existing", "updated", "updated", "updated", "updated"],
            second.Select(r => r.Outcome));
    }

    [IntegrationFact]
    public async System.Threading.Tasks.Task CorrectedOru_UpdatesTheOriginalResourcesInPlace()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var client = Client(http);
        var run = new UniqueRun();

        var originalBundle = run.Map("oru_r01_cbc_abnormal.hl7");
        var original = await client.PostTransactionAsync(originalBundle);
        var corrected = await client.PostTransactionAsync(run.Map("oru_r01_cbc_corrected.hl7"));

        var hgb = IndexOfHemoglobin(originalBundle);
        var report = originalBundle.Entry.FindIndex(e => e.Resource is DiagnosticReport);

        // Same resources, updated rather than created again.
        Assert.Equal(original[hgb].ServerId, corrected[hgb].ServerId);
        Assert.Equal(original[report].ServerId, corrected[report].ServerId);
        Assert.Equal(("created", "updated"), (original[hgb].Outcome, corrected[hgb].Outcome));
        Assert.NotEqual(original[hgb].Version, corrected[hgb].Version);

        // Version IDs are GUIDs on Firely, so count the history instead of reading "2" from the ID.
        Assert.Equal(2, await client.VersionCountAsync(corrected[hgb].ServerId));

        var observation = await client.ReadAsync<Observation>(corrected[hgb].ServerId);
        Assert.Equal(ObservationStatus.Corrected, observation.Status);
        Assert.Equal(11.4m, Assert.IsType<Quantity>(observation.Value).Value);

        var diagnosticReport = await client.ReadAsync<DiagnosticReport>(corrected[report].ServerId);
        Assert.Equal(DiagnosticReport.DiagnosticReportStatus.Corrected, diagnosticReport.Status);
        // The updated report still lists the same three Observations, not new copies.
        Assert.Equal(
            original.Where(r => r.ResourceType == "Observation").Select(r => r.ServerId),
            diagnosticReport.Result.Select(r => TransactionResponse.NormalizeLocation(r.Reference)));
    }
}
