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

    [Fact]
    public void Sample_EveryEntryIsConditionalCreate()
    {
        var bundle = new OrmO01Mapper().Map(Messages.Sample("orm_o01_new_order.hl7")).Bundle;

        Assert.Equal(
            [
                "identifier=urn%3Ahl7v2%3Aassigning-authority%3ASYNTH_HOSP%7C200789",
                "identifier=http%3A%2F%2Fhl7.org%2Ffhir%2Fsid%2Fus-npi%7C1234567893",
                "identifier=urn%3Ahl7v2%3Aplacer%3ASYNTH_HOSP%7CORD2001",
            ],
            bundle.Entry.Select(e => e.Request.IfNoneExist));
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
    public void EveryEntryIsConditionalCreate()
    {
        var bundle = Cbc();

        Assert.Equal(
            [
                "identifier=urn%3Ahl7v2%3Aassigning-authority%3ASYNTH_HOSP%7C200789",
                "identifier=http%3A%2F%2Fhl7.org%2Ffhir%2Fsid%2Fus-npi%7C1234567893",
                "identifier=urn%3Ahl7v2%3Afiller%3ASYNTH_LAB%7CLAB5002",
                "identifier=urn%3Ahl7v2%3Afiller%3ASYNTH_LAB%7CLAB5002-718-7",
                "identifier=urn%3Ahl7v2%3Afiller%3ASYNTH_LAB%7CLAB5002-6690-2",
                "identifier=urn%3Ahl7v2%3Afiller%3ASYNTH_LAB%7CLAB5002-777-3",
            ],
            bundle.Entry.Select(e => e.Request.IfNoneExist));
        Assert.All(bundle.Entry, e => Assert.Equal(Bundle.HTTPVerb.POST, e.Request.Method));
    }
}

public class ConditionalCreateTests
{
    [Fact]
    public void EncodesSystemAndValue()
    {
        var query = ConditionalCreate.IfNoneExist(new Identifier("http://hl7.org/fhir/sid/us-npi", "1234567893"));
        Assert.Equal("identifier=http%3A%2F%2Fhl7.org%2Ffhir%2Fsid%2Fus-npi%7C1234567893", query);
    }

    [Fact]
    public void EscapesSearchSpecialCharactersThenPercentEncodes()
    {
        // FHIR search escaping first (\| \, \$ \\), then URL encoding of the whole token.
        var query = ConditionalCreate.IfNoneExist(new Identifier("urn:x", @"A|B,C$D\E F"));
        Assert.Equal("identifier=urn%3Ax%7CA%5C%7CB%5C%2CC%5C%24D%5C%5CE%20F", query);
    }

    [Theory]
    [InlineData(null, "123")]
    [InlineData("", "123")]
    [InlineData("urn:x", null)]
    [InlineData("urn:x", " ")]
    public void MissingSystemOrValue_GivesNull(string? system, string? value)
    {
        Assert.Null(ConditionalCreate.IfNoneExist(new Identifier(system, value)));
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
    [Fact]
    public void ResourceWithoutIdentifier_HasNoIfNoneExistAndWarns()
    {
        var context = new MappingContext();
        var builder = new TransactionBuilder(Guid.NewGuid, context);

        builder.Add(new Patient(), null);

        Assert.Null(builder.Bundle.Entry.Single().Request.IfNoneExist);
        Assert.Contains(context.Warnings, w => w.StartsWith("Patient has no identifier"));
    }

    [Fact]
    public void DuplicateIdentifier_NotReusable_DropsIfNoneExistOnSecondAndWarns()
    {
        // Two OBX with the same code and no sub-ID would collide. Sending two identical conditional creates
        // in one transaction is an error on most servers, so the second goes without one.
        var context = new MappingContext();
        var builder = new TransactionBuilder(Guid.NewGuid, context);
        var id = new Identifier("urn:x", "1");

        builder.Add(new Observation(), id);
        builder.Add(new Observation(), id);

        Assert.Equal(2, builder.Bundle.Entry.Count);
        Assert.NotNull(builder.Bundle.Entry[0].Request.IfNoneExist);
        Assert.Null(builder.Bundle.Entry[1].Request.IfNoneExist);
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
