// FHIR model properties are nullable; asserts on chained members are fine to dereference here.
#nullable disable warnings

using Hl7.Fhir.Model;
using Hl7.Fhir.Validation;
using Hl7FhirBridge.Core.Mapping;

namespace Hl7FhirBridge.Core.Tests.Mapping;

internal static class Messages
{
    public static Hl7Message Sample(string fileName) =>
        Hl7Message.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", fileName)));

    /// <summary>An ORM from SYNTH_HOSP (placer) to SYNTH_LAB (filler) with the given segments after MSH.</summary>
    public static Hl7Message Orm(params string[] segments) =>
        Hl7Message.Parse(string.Join("\r",
            ["MSH|^~\\&|EHRSYS|SYNTH_HOSP|FHIRBRIDGE|SYNTH_LAB|20261127100000||ORM^O01^ORM_O01|1|P|2.5.1", .. segments]));

    public static Func<Guid> SequentialIds()
    {
        var next = 0;
        return () => new Guid($"00000000-0000-0000-0000-{++next:D12}");
    }

    public static IEnumerable<T> Resources<T>(this Bundle bundle) where T : Resource =>
        bundle.Entry.Select(e => e.Resource).OfType<T>();

    public static Bundle.EntryComponent EntryFor<T>(this Bundle bundle) where T : Resource =>
        bundle.Entry.Single(e => e.Resource is T);
}

public class ServiceRequestMapperTests
{
    private const string Pid = "PID|1||200789^^^SYNTH_HOSP^MR||Rivera^Marco";

    private static (ServiceRequest Request, MappingContext Context) Map(string orc, string obr)
    {
        var message = Messages.Orm(orc, obr);
        var context = new MappingContext();
        var request = ServiceRequestMapper.Map(
            message.Segments("ORC").SingleOrDefault(), message.Segments("OBR").Single(),
            OrderFacilities.ForOrder(message.Segments("MSH").Single()), context);
        return (request, context);
    }

    [Theory]
    [InlineData("NW", RequestStatus.Active)]
    [InlineData("CA", RequestStatus.Revoked)]
    [InlineData("DC", RequestStatus.Revoked)]
    [InlineData("HD", RequestStatus.OnHold)]
    [InlineData("XO", RequestStatus.Unknown)]
    [InlineData("", RequestStatus.Unknown)]
    public void Status_FromOrc1(string orderControl, RequestStatus expected)
    {
        var (request, _) = Map($"ORC|{orderControl}|ORD1", "OBR|1|ORD1||58410-2^CBC^LN");
        Assert.Equal(expected, request.Status);
    }

    [Fact]
    public void Intent_IsAlwaysOrder()
    {
        var (request, _) = Map("ORC|CA|ORD1", "OBR|1|ORD1||58410-2^CBC^LN");
        Assert.Equal(RequestIntent.Order, request.Intent);
    }

    [Theory]
    [InlineData("R", RequestPriority.Routine)]
    [InlineData("S", RequestPriority.Stat)]
    [InlineData("A", RequestPriority.Asap)]
    public void Priority_FromObr27Component6(string v2, RequestPriority expected)
    {
        var (request, context) = Map("ORC|NW|ORD1", $"OBR|1|ORD1||58410-2^CBC^LN{new string('|', 23)}^^^20261127100000^^{v2}");

        Assert.Equal(expected, request.Priority);
        Assert.Empty(context.Warnings);
    }

    [Fact]
    public void Priority_UnmappedCode_IsUnsetWithWarning()
    {
        var (request, context) = Map("ORC|NW|ORD1", $"OBR|1|ORD1||58410-2^CBC^LN{new string('|', 23)}^^^^^T");

        Assert.Null(request.Priority);
        Assert.Contains(context.Warnings, w => w.Contains("OBR-27.6") && w.Contains("'T'"));
    }

    [Fact]
    public void CodeAndAuthoredOn()
    {
        var (request, _) = Map("ORC|NW|ORD1|||||||20261127100000", "OBR|1|ORD1||58410-2^CBC panel^LN");

        Assert.Equal((CodeSystems.Loinc, "58410-2"), (request.Code.Coding.Single().System, request.Code.Coding.Single().Code));
        Assert.Equal("2026-11-27T10:00:00-05:00", request.AuthoredOn);
    }

    [Fact]
    public void Identifiers_FromOrc_UseOrderDirectionFacilities()
    {
        // ORM: MSH-4 (SYNTH_HOSP) is the placer and MSH-6 (SYNTH_LAB) the filler, the opposite of ORU.
        var (request, _) = Map("ORC|NW|ORD1|LAB1", "OBR|1|||58410-2^CBC^LN");

        Assert.Equal(
            [("PLAC", "urn:hl7v2:placer:SYNTH_HOSP", "ORD1"), ("FILL", "urn:hl7v2:filler:SYNTH_LAB", "LAB1")],
            request.Identifier.Select(i => (i.Type.Coding.Single().Code, i.System, i.Value)));
    }

    [Fact]
    public void Identifiers_FallBackToObr2AndObr3()
    {
        var (request, _) = Map("ORC|NW", "OBR|1|ORD9^EHR_NS|LAB9|58410-2^CBC^LN");

        Assert.Equal(
            [("PLAC", "urn:hl7v2:assigning-authority:EHR_NS", "ORD9"), ("FILL", "urn:hl7v2:filler:SYNTH_LAB", "LAB9")],
            request.Identifier.Select(i => (i.Type.Coding.Single().Code, i.System, i.Value)));
    }

    [Fact]
    public void Identifiers_FillerAbsent_OnlyPlacer()
    {
        var (request, _) = Map("ORC|NW|ORD1", "OBR|1|ORD1||58410-2^CBC^LN");
        Assert.Equal("PLAC", request.Identifier.Single().Type.Coding.Single().Code);
    }

    [Fact]
    public void OrderingProvider_PrefersOrc12_FallsBackToObr16()
    {
        var message = Messages.Orm(
            "ORC|NW|ORD1||||||||||1111111111^Orc^Olive^^^^^^NPI",
            $"OBR|1|ORD1||58410-2^CBC^LN{new string('|', 12)}2222222222^Obr^Oscar^^^^^^NPI");
        var orc = message.Segments("ORC").Single();
        var obr = message.Segments("OBR").Single();

        Assert.Equal("1111111111", ServiceRequestMapper.OrderingProvider(orc, obr).GetComponent(1));

        var orcWithoutProvider = Messages.Orm("ORC|NW|ORD1", obr.Field(1).Raw).Segments("ORC").Single();
        Assert.Equal("2222222222", ServiceRequestMapper.OrderingProvider(orcWithoutProvider, obr).GetComponent(1));
        Assert.Equal("2222222222", ServiceRequestMapper.OrderingProvider(null, obr).GetComponent(1));
    }
}

public class PractitionerMapperTests
{
    private static Practitioner Map(string xcn) =>
        PractitionerMapper.Map(Messages.Orm($"ORC|NW|||||||||||{xcn}").Segments("ORC").Single().GetRepetitions(12)[0],
            new MappingOptions());

    [Fact]
    public void NpiInXcn9_UsesUsNpiSystem()
    {
        var practitioner = Map("1234567893^Smith^Alan^Q^Jr^Dr^^^NPI");

        var identifier = practitioner.Identifier.Single();
        Assert.Equal(PractitionerMapper.NpiSystem, identifier.System);
        Assert.Equal("1234567893", identifier.Value);

        var name = practitioner.Name.Single();
        Assert.Equal("Smith", name.Family);
        Assert.Equal(["Alan", "Q"], name.Given);
        Assert.Equal(["Dr"], name.Prefix);
        Assert.Equal(["Jr"], name.Suffix);
    }

    [Fact]
    public void NpiInXcn13_AlsoUsesUsNpiSystem()
    {
        var identifier = Map("1234567893^Smith^Alan^^^^^^CMS^^^^NPI").Identifier.Single();

        Assert.Equal(PractitionerMapper.NpiSystem, identifier.System);
        Assert.Equal("NPI", identifier.Type.Coding.Single().Code);
    }

    [Fact]
    public void OtherAuthority_UsesAssigningAuthoritySystem()
    {
        Assert.Equal("urn:hl7v2:assigning-authority:SYNTH_HOSP", Map("D123^Smith^Alan^^^^^^SYNTH_HOSP").Identifier.Single().System);
    }

    [Fact]
    public void NameOnly_HasNoIdentifier()
    {
        var practitioner = Map("^Smith^Alan");
        Assert.Empty(practitioner.Identifier);
        Assert.Equal("Smith", practitioner.Name.Single().Family);
    }
}

public class OrmO01MapperTests
{
    [Fact]
    public void Sample_MapsPatientPractitionerAndServiceRequest()
    {
        var result = new OrmO01Mapper(newId: Messages.SequentialIds()).Map(Messages.Sample("orm_o01_new_order.hl7"));
        var bundle = result.Bundle;

        Assert.Empty(result.Warnings);
        Assert.Equal(["Patient", "Practitioner", "ServiceRequest"], bundle.Entry.Select(e => e.Resource.TypeName));

        var request = bundle.Resources<ServiceRequest>().Single();
        Assert.Equal(RequestStatus.Active, request.Status);
        Assert.Equal(RequestIntent.Order, request.Intent);
        Assert.Equal(RequestPriority.Routine, request.Priority);
        Assert.Equal("58410-2", request.Code.Coding.Single().Code);
        Assert.Equal("2026-11-27T10:00:00-05:00", request.AuthoredOn);
        Assert.Equal(bundle.EntryFor<Patient>().FullUrl, request.Subject.Reference);
        Assert.Equal(bundle.EntryFor<Practitioner>().FullUrl, request.Requester.Reference);

        var placer = ServiceRequestMapper.PlacerIdentifier(request);
        Assert.Equal(("urn:hl7v2:placer:SYNTH_HOSP", "ORD2001"), (placer.System, placer.Value));

        var npi = bundle.Resources<Practitioner>().Single().Identifier.Single();
        Assert.Equal((PractitionerMapper.NpiSystem, "1234567893"), (npi.System, npi.Value));
    }

    private static string Id(string type, string system, string value) => DeterministicId.For(type, new Identifier(system, value));

    [Fact]
    public void Sample_WriteStrategyPerResourceType()
    {
        var bundle = new OrmO01Mapper().Map(Messages.Sample("orm_o01_new_order.hl7")).Bundle;

        Assert.Equal(
            [
                (Bundle.HTTPVerb.POST, "Patient", "identifier=urn%3Ahl7v2%3Aassigning-authority%3ASYNTH_HOSP%7C200789"),
                (Bundle.HTTPVerb.POST, "Practitioner", "identifier=http%3A%2F%2Fhl7.org%2Ffhir%2Fsid%2Fus-npi%7C1234567893"),
                (Bundle.HTTPVerb.PUT, $"ServiceRequest/{Id("ServiceRequest", "urn:hl7v2:placer:SYNTH_HOSP", "ORD2001")}", (string)null),
            ],
            bundle.Entry.Select(e => (e.Request.Method.Value, e.Request.Url, e.Request.IfNoneExist)));
    }

    [Fact]
    public void SameProviderOnTwoOrders_IsOnePractitioner()
    {
        var bundle = new OrmO01Mapper().Map(Messages.Orm(
            "PID|1||200789^^^SYNTH_HOSP^MR||Rivera^Marco",
            "ORC|NW|ORD1||||||||||1234567893^Smith^Alan^^^^^^NPI",
            "OBR|1|ORD1||58410-2^CBC^LN",
            "ORC|NW|ORD2||||||||||1234567893^Smith^Alan^^^^^^NPI",
            "OBR|2|ORD2||51990-0^BMP^LN")).Bundle;

        var practitionerUrl = bundle.EntryFor<Practitioner>().FullUrl;
        var requests = bundle.Resources<ServiceRequest>().ToList();
        Assert.Equal(2, requests.Count);
        Assert.All(requests, r => Assert.Equal(practitionerUrl, r.Requester.Reference));
    }

    [Fact]
    public void Bundle_PassesSdkValidation()
    {
        var bundle = new OrmO01Mapper().Map(Messages.Sample("orm_o01_new_order.hl7")).Bundle;
        Assert.Empty(bundle.Validate(ModelInfo.ModelInspector, validateRecursively: true).Select(e => e.Message));
    }

    [Fact]
    public void Dispatcher_PicksMapperFromMsh9()
    {
        Assert.Contains(MessageTypes.Map(Messages.Sample("orm_o01_new_order.hl7")).Bundle.Entry, e => e.Resource is ServiceRequest);
        Assert.Contains(MessageTypes.Map(Messages.Sample("oru_r01_cbc_abnormal.hl7")).Bundle.Entry, e => e.Resource is DiagnosticReport);

        var adt = Hl7Message.Parse("MSH|^~\\&|A|B|C|D|20261127||ADT^A01|1|P|2.5.1");
        Assert.Contains("ADT^A01", Assert.Throws<ArgumentException>(() => MessageTypes.Map(adt)).Message);
    }
}

public class OruOrderLinkTests
{
    private const string Filler = "urn:hl7v2:filler:SYNTH_LAB";

    private static string Id(string type, string system, string value) => DeterministicId.For(type, new Identifier(system, value));

    private static Bundle Cbc() => new OruR01Mapper(newId: Messages.SequentialIds()).Map(Messages.Sample("oru_r01_cbc_abnormal.hl7")).Bundle;

    [Fact]
    public void BasedOn_IsLogicalReferenceToPlacerId()
    {
        var report = Cbc().Resources<DiagnosticReport>().Single();

        var basedOn = Assert.Single(report.BasedOn);
        Assert.Null(basedOn.Reference);
        Assert.Equal("ServiceRequest", basedOn.Type);
        Assert.Equal(("urn:hl7v2:placer:SYNTH_HOSP", "ORD1002"), (basedOn.Identifier.System, basedOn.Identifier.Value));
        Assert.Equal("PLAC", basedOn.Identifier.Type.Coding.Single().Code);
    }

    [Fact]
    public void BasedOn_MatchesTheOrdersPlacerIdentifier()
    {
        // The same order sent as ORM (hospital to lab) and reported as ORU (lab to hospital) must get the
        // same placer system, even though MSH-4 and MSH-6 swap.
        var orm = Messages.Orm("PID|1||200789^^^SYNTH_HOSP^MR", "ORC|NW|ORD1002", "OBR|1|ORD1002||58410-2^CBC^LN");
        var placer = ServiceRequestMapper.PlacerIdentifier(new OrmO01Mapper().Map(orm).Bundle.Resources<ServiceRequest>().Single());
        var basedOn = Cbc().Resources<DiagnosticReport>().Single().BasedOn.Single().Identifier;

        Assert.Equal((placer.System, placer.Value), (basedOn.System, basedOn.Value));
    }

    [Fact]
    public void BasedOn_IsCopyNotSharedInstance()
    {
        var report = Cbc().Resources<DiagnosticReport>().Single();
        Assert.NotSame(report.Identifier.First(), report.BasedOn.Single().Identifier);
    }

    [Fact]
    public void OrderingPractitioner_FromObr16()
    {
        var npi = Cbc().Resources<Practitioner>().Single().Identifier.Single();
        Assert.Equal((PractitionerMapper.NpiSystem, "1234567893"), (npi.System, npi.Value));
    }

    [Fact]
    public void WriteStrategyPerResourceType()
    {
        // Demographics: create once, never overwrite. Clinical results: conditional update, so a corrected
        // message replaces the original.
        var bundle = Cbc();

        Assert.Equal(
            [
                (Bundle.HTTPVerb.POST, "Patient", "identifier=urn%3Ahl7v2%3Aassigning-authority%3ASYNTH_HOSP%7C200789"),
                (Bundle.HTTPVerb.POST, "Practitioner", "identifier=http%3A%2F%2Fhl7.org%2Ffhir%2Fsid%2Fus-npi%7C1234567893"),
                (Bundle.HTTPVerb.PUT, $"DiagnosticReport/{Id("DiagnosticReport", Filler, "LAB5002")}", (string)null),
                (Bundle.HTTPVerb.PUT, $"Observation/{Id("Observation", Filler, "LAB5002-718-7")}", null),
                (Bundle.HTTPVerb.PUT, $"Observation/{Id("Observation", Filler, "LAB5002-6690-2")}", null),
                (Bundle.HTTPVerb.PUT, $"Observation/{Id("Observation", Filler, "LAB5002-777-3")}", null),
            ],
            bundle.Entry.Select(e => (e.Request.Method.Value, e.Request.Url, e.Request.IfNoneExist)));
    }

    [Fact]
    public void References_UseTypeIdForPutEntries_AndUrnUuidForPostEntries()
    {
        // A server must resolve urn:uuid references to POST entries. Entries written by ID are linked by
        // Type/id, so there's nothing to resolve (Firely doesn't resolve urn:uuid links to PUT entries).
        var bundle = Cbc();
        var report = bundle.Resources<DiagnosticReport>().Single();

        Assert.All(bundle.Entry, e => Assert.StartsWith("urn:uuid:", e.FullUrl));
        Assert.Equal(
            bundle.Resources<Observation>().Select(o => $"Observation/{o.Id}"),
            report.Result.Select(r => r.Reference));
        Assert.Equal(bundle.EntryFor<Patient>().FullUrl, report.Subject.Reference);
        Assert.All(bundle.Resources<Observation>(), o => Assert.Equal(bundle.EntryFor<Patient>().FullUrl, o.Subject.Reference));
    }

    [Fact]
    public void Ids_AreStableAcrossRuns()
    {
        Assert.Equal(Cbc().Entry.Select(e => e.Request.Url), Cbc().Entry.Select(e => e.Request.Url));
    }
}

public class CorrectedResultTests
{
    private static Bundle Corrected() => new OruR01Mapper().Map(Messages.Sample("oru_r01_cbc_corrected.hl7")).Bundle;

    [Fact]
    public void Obr25C_MakesReportCorrected()
    {
        Assert.Equal(DiagnosticReport.DiagnosticReportStatus.Corrected, Corrected().Resources<DiagnosticReport>().Single().Status);
    }

    [Fact]
    public void Obx11C_MakesHemoglobinCorrectedWithNewValue_OthersStayFinal()
    {
        var observations = Corrected().Resources<Observation>().ToDictionary(o => o.Code.Coding.Single().Code);

        var hgb = observations["718-7"];
        Assert.Equal(ObservationStatus.Corrected, hgb.Status);
        Assert.Equal(11.4m, Assert.IsType<Quantity>(hgb.Value).Value);

        Assert.Equal(ObservationStatus.Final, observations["6690-2"].Status);
        Assert.Equal(ObservationStatus.Final, observations["777-3"].Status);
    }

    [Fact]
    public void CorrectedMessage_TargetsTheSameResourcesAsTheOriginal()
    {
        // The conditional update URLs are what make a correction overwrite the original, so they must match.
        static IEnumerable<string> Urls(string sample) =>
            new OruR01Mapper().Map(Messages.Sample(sample)).Bundle.Entry.Select(e => e.Request.Url);

        Assert.Equal(Urls("oru_r01_cbc_abnormal.hl7"), Urls("oru_r01_cbc_corrected.hl7"));
    }
}

public class IdentifierQueryTests
{
    [Fact]
    public void EncodesSystemAndValue()
    {
        var query = IdentifierQuery.For(new Identifier("http://hl7.org/fhir/sid/us-npi", "1234567893"));
        Assert.Equal("identifier=http%3A%2F%2Fhl7.org%2Ffhir%2Fsid%2Fus-npi%7C1234567893", query);
    }

    [Fact]
    public void EscapesSearchSpecialCharactersThenPercentEncodes()
    {
        // FHIR search escaping first (\| \, \$ \\), then URL encoding of the whole token.
        var query = IdentifierQuery.For(new Identifier("urn:x", @"A|B,C$D\E F"));
        Assert.Equal("identifier=urn%3Ax%7CA%5C%7CB%5C%2CC%5C%24D%5C%5CE%20F", query);
    }

    [Theory]
    [InlineData(null, "123")]
    [InlineData("", "123")]
    [InlineData("urn:x", null)]
    [InlineData("urn:x", " ")]
    public void MissingSystemOrValue_GivesNull(string? system, string? value)
    {
        Assert.Null(IdentifierQuery.For(new Identifier(system, value)));
    }
}

public class ResultIdentifierTests
{
    private static Hl7Segment Obx(string line) =>
        Hl7Message.Parse("MSH|^~\\&|A|B|C|D|20261127||ORU^R01|1|P|2.5.1\r" + line).Segments("OBX").Single();

    private static readonly Identifier Filler = new("urn:hl7v2:filler:SYNTH_LAB", "LAB5002");

    [Fact]
    public void FillerNumberAndCode()
    {
        var id = ObservationMapper.ResultIdentifier(Filler, Obx("OBX|1|NM|718-7^Hemoglobin^LN||10.9"));
        Assert.Equal(("urn:hl7v2:filler:SYNTH_LAB", "LAB5002-718-7"), (id.System, id.Value));
    }

    [Fact]
    public void SubIdIsAppended()
    {
        var id = ObservationMapper.ResultIdentifier(Filler, Obx("OBX|1|NM|718-7^Hemoglobin^LN|2|10.9"));
        Assert.Equal("LAB5002-718-7-2", id.Value);
    }

    [Fact]
    public void NoFillerSystemOrNoCode_GivesNull()
    {
        Assert.Null(ObservationMapper.ResultIdentifier(new Identifier(null, "LAB5002"), Obx("OBX|1|NM|718-7^Hgb^LN||1")));
        Assert.Null(ObservationMapper.ResultIdentifier(null, Obx("OBX|1|NM|718-7^Hgb^LN||1")));
        Assert.Null(ObservationMapper.ResultIdentifier(Filler, Obx("OBX|1|NM|||1")));
    }
}

public class TransactionBuilderTests
{
    [Theory]
    [InlineData("Patient", WriteMode.CreateIfNoneExist)]
    [InlineData("Practitioner", WriteMode.CreateIfNoneExist)]
    [InlineData("Observation", WriteMode.UpdateById)]
    [InlineData("DiagnosticReport", WriteMode.UpdateById)]
    [InlineData("ServiceRequest", WriteMode.UpdateById)]
    public void WriteStrategy_PerType(string type, WriteMode expected) => Assert.Equal(expected, WriteStrategy.For(type));

    [Theory]
    [InlineData(typeof(Patient))]
    [InlineData(typeof(Practitioner))]
    public void Demographics_PostWithIfNoneExist(Type resourceType)
    {
        var builder = new TransactionBuilder(() => new Guid("00000000-0000-0000-0000-000000000009"), new MappingContext());
        var resource = (Resource)Activator.CreateInstance(resourceType);

        var reference = builder.Add(resource, new Identifier("urn:x", "1"));

        var entry = builder.Bundle.Entry.Single();
        Assert.Equal((Bundle.HTTPVerb.POST, resource.TypeName, "identifier=urn%3Ax%7C1"),
            (entry.Request.Method.Value, entry.Request.Url, entry.Request.IfNoneExist));
        Assert.Null(resource.Id);
        Assert.Equal("urn:uuid:00000000-0000-0000-0000-000000000009", entry.FullUrl);
        Assert.Equal(entry.FullUrl, reference);
    }

    [Theory]
    [InlineData(typeof(Observation))]
    [InlineData(typeof(DiagnosticReport))]
    [InlineData(typeof(ServiceRequest))]
    public void ClinicalResources_PutById(Type resourceType)
    {
        var builder = new TransactionBuilder(Guid.NewGuid, new MappingContext());
        var resource = (Resource)Activator.CreateInstance(resourceType);

        var reference = builder.Add(resource, new Identifier("urn:x", "1"));

        var entry = builder.Bundle.Entry.Single();
        var id = DeterministicId.For(resource.TypeName, new Identifier("urn:x", "1"));
        Assert.Equal(id, resource.Id);
        Assert.Equal((Bundle.HTTPVerb.PUT, $"{resource.TypeName}/{id}", (string)null),
            (entry.Request.Method.Value, entry.Request.Url, entry.Request.IfNoneExist));
        Assert.Equal($"urn:uuid:{id}", entry.FullUrl);
        Assert.Equal($"{resource.TypeName}/{id}", reference);
    }

    [Fact]
    public void IfNoneExist_IsUrlEncoded()
    {
        var builder = new TransactionBuilder(Guid.NewGuid, new MappingContext());

        builder.Add(new Patient(), new Identifier("urn:hl7v2:assigning-authority:SYNTH HOSP", "200|789"));

        Assert.Equal("identifier=urn%3Ahl7v2%3Aassigning-authority%3ASYNTH%20HOSP%7C200%5C%7C789",
            builder.Bundle.Entry.Single().Request.IfNoneExist);
    }

    [Theory]
    [InlineData(typeof(Patient))]
    [InlineData(typeof(Observation))]
    public void ResourceWithoutIdentifier_IsPlainPostAndWarns(Type resourceType)
    {
        var context = new MappingContext();
        var builder = new TransactionBuilder(Guid.NewGuid, context);
        var resource = (Resource)Activator.CreateInstance(resourceType);

        builder.Add(resource, null);

        var request = builder.Bundle.Entry.Single().Request;
        Assert.Equal((Bundle.HTTPVerb.POST, resource.TypeName, (string)null), (request.Method.Value, request.Url, request.IfNoneExist));
        Assert.Contains(context.Warnings, w => w.StartsWith($"{resource.TypeName} has no identifier"));
    }

    [Fact]
    public void DuplicateIdentifier_NotReusable_SecondIsPlainPostAndWarns()
    {
        // Two OBX with the same code and no sub-ID would collide. Two conditional writes on the same
        // identifier in one transaction is an error on most servers, so the second is a plain POST.
        var context = new MappingContext();
        var builder = new TransactionBuilder(Guid.NewGuid, context);
        var id = new Identifier("urn:x", "1");

        builder.Add(new Observation(), id);
        builder.Add(new Observation(), id);

        Assert.Equal(2, builder.Bundle.Entry.Count);
        Assert.Equal((Bundle.HTTPVerb.PUT, $"Observation/{DeterministicId.For("Observation", id)}"),
            (builder.Bundle.Entry[0].Request.Method.Value, builder.Bundle.Entry[0].Request.Url));
        Assert.Equal((Bundle.HTTPVerb.POST, "Observation"),
            (builder.Bundle.Entry[1].Request.Method.Value, builder.Bundle.Entry[1].Request.Url));
        Assert.Contains(context.Warnings, w => w.Contains("share identifier urn:x|1"));
    }

    [Fact]
    public void DuplicateIdentifier_Reusable_ReturnsFirstFullUrl()
    {
        var builder = new TransactionBuilder(Guid.NewGuid, new MappingContext());
        var id = new Identifier(PractitionerMapper.NpiSystem, "1234567893");

        var first = builder.Add(new Practitioner(), id, reuseIfSameIdentifier: true);
        var second = builder.Add(new Practitioner(), id, reuseIfSameIdentifier: true);

        Assert.Equal(first, second);
        Assert.Single(builder.Bundle.Entry);
    }
}

public class DeterministicIdTests
{
    [Fact]
    public void V5_MatchesRfc4122ReferenceValue()
    {
        // uuid5(NAMESPACE_DNS, "www.example.com") as given by Python's uuid module and other implementations.
        var dns = new Guid("6ba7b810-9dad-11d1-80b4-00c04fd430c8");
        Assert.Equal(new Guid("2ed6657d-e927-568b-95e1-2665a8aea6a2"), DeterministicId.V5(dns, "www.example.com"));
    }

    [Fact]
    public void SameInput_SameId_DifferentTypeOrValue_DifferentId()
    {
        var id = new Identifier("urn:hl7v2:filler:SYNTH_LAB", "LAB5002");

        Assert.Equal(DeterministicId.For("DiagnosticReport", id), DeterministicId.For("DiagnosticReport", new Identifier(id.System, id.Value)));
        Assert.NotEqual(DeterministicId.For("DiagnosticReport", id), DeterministicId.For("Observation", id));
        Assert.NotEqual(DeterministicId.For("DiagnosticReport", id), DeterministicId.For("DiagnosticReport", new Identifier(id.System, "LAB5003")));
    }

    [Fact]
    public void Id_IsAValidFhirId()
    {
        // FHIR ids: [A-Za-z0-9\-\.]{1,64}
        Assert.Matches(@"^[A-Za-z0-9\-\.]{1,64}$", DeterministicId.For("Observation", new Identifier("urn:x", "a|b c")));
    }
}
