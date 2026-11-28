// FHIR model properties are nullable; asserts on chained members are fine to dereference here.
#nullable disable warnings

using Hl7.Fhir.Model;
using Hl7.Fhir.Validation;
using Hl7FhirBridge.Core.Mapping;

namespace Hl7FhirBridge.Core.Tests.Mapping;

public class OruR01MapperTests
{
    private static Hl7Message LoadSample(string fileName) =>
        Hl7Message.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", fileName)));

    /// <summary>00000000-0000-0000-0000-000000000001, ...02, and so on.</summary>
    private static Func<Guid> SequentialIds()
    {
        var next = 0;
        return () => new Guid($"00000000-0000-0000-0000-{++next:D12}");
    }

    private static MappingResult MapSample(string fileName) =>
        new OruR01Mapper(newId: SequentialIds()).Map(LoadSample(fileName));

    private static IEnumerable<T> Resources<T>(Bundle bundle) where T : Resource =>
        bundle.Entry.Select(e => e.Resource).OfType<T>();

    private static Observation ObservationWithLoinc(Bundle bundle, string loinc) =>
        Resources<Observation>(bundle).Single(o => o.Code.Coding.Any(c => c.System == CodeSystems.Loinc && c.Code == loinc));

    [Fact]
    public void Bundle_IsTransactionWithUrnUuidEntries()
    {
        var bundle = MapSample("oru_r01_cbc_abnormal.hl7").Bundle;

        Assert.Equal(Bundle.BundleType.Transaction, bundle.Type);
        Assert.Equal(
            ["Patient", "Practitioner", "DiagnosticReport", "Observation", "Observation", "Observation"],
            bundle.Entry.Select(e => e.Resource.TypeName));
        // Patient and Practitioner take the injected IDs. The rest get IDs calculated from their identifiers,
        // with fullUrl urn:uuid:<that id>.
        Assert.Equal(
            ["urn:uuid:00000000-0000-0000-0000-000000000001", "urn:uuid:00000000-0000-0000-0000-000000000002"],
            bundle.Entry.Take(2).Select(e => e.FullUrl));
        Assert.All(bundle.Entry.Skip(2), e => Assert.Equal($"urn:uuid:{e.Resource.Id}", e.FullUrl));
        // Each URL starts with its resource type, whether it's "Patient" (POST) or "Observation?identifier=..." (PUT).
        Assert.All(bundle.Entry, e => Assert.StartsWith(e.Resource.TypeName, e.Request.Url));
    }

    [Fact]
    public void Patient_JaneDoe_FromBmpSample()
    {
        var patient = Resources<Patient>(MapSample("oru_r01_bmp_normal.hl7").Bundle).Single();

        var identifier = Assert.Single(patient.Identifier);
        Assert.Equal("100456", identifier.Value);
        Assert.Equal("urn:hl7v2:assigning-authority:SYNTH_HOSP", identifier.System);
        Assert.Equal(CodeSystems.V2IdentifierType, identifier.Type.Coding.Single().System);
        Assert.Equal("MR", identifier.Type.Coding.Single().Code);

        var name = Assert.Single(patient.Name);
        Assert.Equal("Doe", name.Family);
        Assert.Equal(["Jane", "Marie"], name.Given);

        Assert.Equal(AdministrativeGender.Female, patient.Gender);
        Assert.Equal("1985-04-12", patient.BirthDate);

        var address = Assert.Single(patient.Address);
        Assert.Equal(["123 Main St"], address.Line);
        Assert.Equal("Bangor", address.City);
        Assert.Equal("ME", address.State);
        Assert.Equal("04401", address.PostalCode);

        var phone = Assert.Single(patient.Telecom);
        Assert.Equal(ContactPoint.ContactPointSystem.Phone, phone.System);
        Assert.Equal(ContactPoint.ContactPointUse.Home, phone.Use);
        Assert.Equal("(207)555-0199", phone.Value);
    }

    [Fact]
    public void Patient_AssigningAuthority_UsesConfiguredSystem()
    {
        var options = new MappingOptions
        {
            AssigningAuthoritySystems = new Dictionary<string, string> { ["SYNTH_HOSP"] = "https://synth-hosp.example/mrn" },
        };
        var bundle = new OruR01Mapper(options).Map(LoadSample("oru_r01_bmp_normal.hl7")).Bundle;

        Assert.Equal("https://synth-hosp.example/mrn", Resources<Patient>(bundle).Single().Identifier.Single().System);
    }

    [Fact]
    public void Hemoglobin_IsLowFinalQuantity()
    {
        var hgb = ObservationWithLoinc(MapSample("oru_r01_cbc_abnormal.hl7").Bundle, "718-7");

        Assert.Equal(ObservationStatus.Final, hgb.Status);
        Assert.Equal("laboratory", hgb.Category.Single().Coding.Single().Code);

        var value = Assert.IsType<Quantity>(hgb.Value);
        Assert.Equal(10.9m, value.Value);
        Assert.Equal("g/dL", value.Code);
        Assert.Equal("g/dL", value.Unit);
        Assert.Equal(CodeSystems.Ucum, value.System);

        var range = Assert.Single(hgb.ReferenceRange);
        Assert.Equal(13.5m, range.Low.Value);
        Assert.Equal(17.5m, range.High.Value);
        Assert.Equal("g/dL", range.Low.Code);
        Assert.Null(range.Text);

        var interpretation = Assert.Single(hgb.Interpretation).Coding.Single();
        Assert.Equal(CodeSystems.ObservationInterpretation, interpretation.System);
        Assert.Equal("L", interpretation.Code);
        Assert.Equal("Low", interpretation.Display);

        Assert.Equal("2026-11-27T09:00:00-05:00", ((FhirDateTime)hgb.Effective).Value);
    }

    [Fact]
    public void Platelets_IsHighQuantity()
    {
        var plt = ObservationWithLoinc(MapSample("oru_r01_cbc_abnormal.hl7").Bundle, "777-3");

        var value = Assert.IsType<Quantity>(plt.Value);
        Assert.Equal(452m, value.Value);
        Assert.Equal("10*3/uL", value.Code);

        var range = Assert.Single(plt.ReferenceRange);
        Assert.Equal(150m, range.Low.Value);
        Assert.Equal(400m, range.High.Value);

        Assert.Equal("H", plt.Interpretation.Single().Coding.Single().Code);
    }

    [Fact]
    public void DiagnosticReport_ReferencesItsObservationsAndEveryoneReferencesThePatient()
    {
        var bundle = MapSample("oru_r01_cbc_abnormal.hl7").Bundle;
        var report = Resources<DiagnosticReport>(bundle).Single();

        Assert.Equal("58410-2", report.Code.Coding.Single().Code);
        Assert.Equal(CodeSystems.Loinc, report.Code.Coding.Single().System);
        Assert.Equal(DiagnosticReport.DiagnosticReportStatus.Final, report.Status);
        Assert.Equal("LAB", report.Category.Single().Coding.Single().Code);
        Assert.Equal("Laboratory", report.Category.Single().Coding.Single().Display);
        Assert.Equal(CodeSystems.V2DiagnosticServiceSection, report.Category.Single().Coding.Single().System);
        Assert.Equal("2026-11-27T09:00:00-05:00", ((FhirDateTime)report.Effective).Value);
        Assert.Equal(new DateTimeOffset(2026, 11, 27, 10, 30, 0, TimeSpan.FromHours(-5)), report.Issued);
        // OBR-2.2 and OBR-3.2 are empty in the sample, so the systems come from MSH-6 and MSH-4.
        Assert.Equal(
            [("PLAC", "urn:hl7v2:placer:SYNTH_HOSP", "ORD1002"), ("FILL", "urn:hl7v2:filler:SYNTH_LAB", "LAB5002")],
            report.Identifier.Select(i => (i.Type.Coding.Single().Code, i.System, i.Value)));

        // Observations are written by ID, so the report links to them as Observation/<id>.
        var observationUrls = bundle.Entry.Where(e => e.Resource is Observation).Select(e => $"Observation/{e.Resource.Id}").ToList();
        Assert.Equal(3, report.Result.Count);
        Assert.Equal(observationUrls, report.Result.Select(r => r.Reference));

        var patientUrl = bundle.Entry.Single(e => e.Resource is Patient).FullUrl;
        Assert.Equal(patientUrl, report.Subject.Reference);
        Assert.All(Resources<Observation>(bundle), o => Assert.Equal(patientUrl, o.Subject.Reference));
    }

    [Theory]
    [InlineData("oru_r01_cbc_abnormal.hl7")]
    [InlineData("oru_r01_bmp_normal.hl7")]
    public void Samples_MapWithoutWarnings(string fileName)
    {
        Assert.Empty(MapSample(fileName).Warnings);
    }

    [Theory]
    [InlineData("oru_r01_cbc_abnormal.hl7")]
    [InlineData("oru_r01_bmp_normal.hl7")]
    public void Bundle_SerializesAndPassesSdkValidation(string fileName)
    {
        var bundle = MapSample(fileName).Bundle;

        // Attribute validation: cardinality, required elements, primitive formats, allowed choice types.
        // It returns the errors rather than throwing.
        var errors = bundle.Validate(ModelInfo.ModelInspector, validateRecursively: true);
        Assert.Empty(errors.Select(e => e.Message));

        var json = FhirJson.Serialize(bundle);
        Assert.Contains("\"resourceType\": \"Bundle\"", json);

        // Structural validation: the SDK's JSON parser rejects unknown elements, bad primitives and so on.
        var roundTripped = FhirJson.Deserialize<Bundle>(json);
        Assert.Equal(bundle.Entry.Count, roundTripped.Entry.Count);
        Assert.True(bundle.IsExactly(roundTripped));
    }

    [Fact]
    public void SdkValidation_CatchesMissingRequiredElements()
    {
        // Proves the check above can fail: an OBX with no OBX-3 maps to an Observation with no code.
        var message = Hl7Message.Parse(
            "MSH|^~\\&|A|B|C|D|20261127||ORU^R01|1|P|2.5.1\r" +
            "PID|1||1^^^H^MR||Roe^Rick\r" +
            "OBR|1|O1|F1|58410-2^CBC^LN\r" +
            "OBX|1|NM|||95|mg/dL|||||F");

        var result = new OruR01Mapper().Map(message);

        Assert.Contains(result.Warnings, w => w.Contains("OBX-3"));
        Assert.NotEmpty(result.Bundle.Validate(ModelInfo.ModelInspector, validateRecursively: true));
    }

    [Fact]
    public void NonOruMessage_IsRejected()
    {
        var ex = Assert.Throws<ArgumentException>(() => new OruR01Mapper().Map(LoadSample("orm_o01_new_order.hl7")));
        Assert.Contains("ORM^O01", ex.Message);
    }

    [Fact]
    public void ObxBeforeAnyObr_IsMappedWithWarning()
    {
        var message = Hl7Message.Parse(
            "MSH|^~\\&|A|B|C|D|20261127||ORU^R01|1|P|2.5.1\r" +
            "PID|1||1^^^H^MR||Roe^Rick\r" +
            "OBX|1|NM|2345-7^Glucose^LN||95|mg/dL|70-99|N|||F");

        var result = new OruR01Mapper().Map(message);

        Assert.Single(Resources<Observation>(result.Bundle));
        Assert.Contains(result.Warnings, w => w.Contains("before any OBR"));
    }
}
