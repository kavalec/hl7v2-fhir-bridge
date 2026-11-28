// FHIR model properties are nullable; asserts on chained members are fine to dereference here.
#nullable disable warnings

using Hl7.Fhir.Model;
using Hl7FhirBridge.Core.Mapping;

namespace Hl7FhirBridge.Core.Tests.Mapping;

public class V2DateTimeTests
{
    private static readonly TimeZoneInfo NewYork = new MappingOptions().DefaultTimeZone;

    [Theory]
    [InlineData("19850412", "1985-04-12")]
    [InlineData("198504", "1985-04")]
    [InlineData("1985", "1985")]
    public void DateOnly_KeepsDatePrecision(string v2, string expected)
    {
        Assert.Equal(expected, V2DateTime.ToFhirDateTime(v2, NewYork));
        Assert.Equal(expected, V2DateTime.ToFhirDate(v2));
    }

    [Theory]
    [InlineData("20261127090000", "2026-11-27T09:00:00-05:00")] // EST
    [InlineData("20260715090000", "2026-07-15T09:00:00-04:00")] // EDT
    [InlineData("202611270900", "2026-11-27T09:00:00-05:00")]   // no seconds: FHIR needs them, so :00
    [InlineData("20261127090000.123", "2026-11-27T09:00:00.123-05:00")]
    public void TimeWithoutOffset_UsesDefaultZone(string v2, string expected)
    {
        Assert.Equal(expected, V2DateTime.ToFhirDateTime(v2, NewYork));
    }

    [Theory]
    [InlineData("20261127090000-0800", "2026-11-27T09:00:00-08:00")]
    [InlineData("20260715090000+0000", "2026-07-15T09:00:00+00:00")]
    [InlineData("202611270900+0530", "2026-11-27T09:00:00+05:30")]
    public void TimeWithOffset_KeepsTheOffset(string v2, string expected)
    {
        Assert.Equal(expected, V2DateTime.ToFhirDateTime(v2, NewYork));
    }

    [Fact]
    public void DefaultZone_IsConfigurable()
    {
        var chicago = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
        Assert.Equal("2026-11-27T09:00:00-06:00", V2DateTime.ToFhirDateTime("20261127090000", chicago));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a date")]
    [InlineData("20261327")]       // month 13
    [InlineData("20260230")]       // Feb 30
    [InlineData("2026112709.5")]   // fraction without seconds
    public void EmptyOrMalformed_GivesNull(string v2)
    {
        Assert.Null(V2DateTime.ToFhirDateTime(v2, NewYork));
        Assert.Null(V2DateTime.ToInstant(v2, NewYork));
    }

    [Fact]
    public void Instant_NeedsATime()
    {
        Assert.Null(V2DateTime.ToInstant("20261127", NewYork));
        Assert.Equal(new DateTimeOffset(2026, 11, 27, 10, 30, 0, TimeSpan.FromHours(-5)),
            V2DateTime.ToInstant("20261127103000", NewYork));
    }
}

public class CodeSystemsTests
{
    [Theory]
    [InlineData("LN", "http://loinc.org")]
    [InlineData("SCT", "http://snomed.info/sct")]
    [InlineData("UCUM", "http://unitsofmeasure.org")]
    [InlineData("I10", "http://hl7.org/fhir/sid/icd-10-cm")]
    [InlineData("ln", "http://loinc.org")]
    public void Known_MapToUris(string abbr, string uri) => Assert.Equal(uri, CodeSystems.ToUri(abbr));

    [Fact]
    public void Unknown_GivesPlaceholderUri() =>
        Assert.Equal("urn:hl7v2:codesystem:99LOCAL", CodeSystems.ToUri("99LOCAL"));

    [Fact]
    public void Empty_GivesNull() => Assert.Null(CodeSystems.ToUri(""));
}

public class ObservationMapperTests
{
    private static Hl7Segment Obx(string line) =>
        Hl7Message.Parse("MSH|^~\\&|A|B|C|D|20261127||ORU^R01|1|P|2.5.1\r" + line).Segments("OBX").Single();

    private static (Observation Observation, MappingContext Context) Map(string obxLine, string obrDateTime = "")
    {
        var context = new MappingContext();
        return (ObservationMapper.Map(Obx(obxLine), obrDateTime, context), context);
    }

    [Fact]
    public void UnknownCodeSystem_GivesPlaceholderUri()
    {
        var (obs, _) = Map("OBX|1|ST|GLU1^Glucose local^99LAB||ok");

        var coding = obs.Code.Coding.Single();
        Assert.Equal("urn:hl7v2:codesystem:99LAB", coding.System);
        Assert.Equal("GLU1", coding.Code);
    }

    [Fact]
    public void AlternateCode_BecomesSecondCoding()
    {
        var (obs, _) = Map("OBX|1|NM|2345-7^Glucose^LN^GLU^Glucose local^99LAB||95|mg/dL");

        Assert.Equal(
            [(CodeSystems.Loinc, "2345-7"), ("urn:hl7v2:codesystem:99LAB", "GLU")],
            obs.Code.Coding.Select(c => (c.System, c.Code)));
    }

    [Fact]
    public void St_GivesValueString()
    {
        var (obs, context) = Map("OBX|1|ST|5778-6^Color of Urine^LN||Yellow");

        Assert.Equal("Yellow", Assert.IsType<FhirString>(obs.Value).Value);
        Assert.Empty(context.Warnings);
    }

    [Fact]
    public void Cwe_GivesValueCodeableConcept()
    {
        var (obs, _) = Map("OBX|1|CWE|600-7^Bacteria identified^LN||3092008^Staphylococcus aureus^SCT");

        var coding = Assert.IsType<CodeableConcept>(obs.Value).Coding.Single();
        Assert.Equal(CodeSystems.Snomed, coding.System);
        Assert.Equal("3092008", coding.Code);
        Assert.Equal("Staphylococcus aureus", coding.Display);
    }

    [Fact]
    public void UnmappedValueType_GivesRawValueStringAndWarning()
    {
        var (obs, context) = Map("OBX|1|SN|1234-5^Titer^LN||^1^:^128");

        Assert.Equal("^1^:^128", Assert.IsType<FhirString>(obs.Value).Value);
        Assert.Contains(context.Warnings, w => w.Contains("'SN'"));
    }

    [Fact]
    public void NonNumericNm_GivesValueStringAndWarning()
    {
        var (obs, context) = Map("OBX|1|NM|2345-7^Glucose^LN||>500|mg/dL");

        Assert.Equal(">500", Assert.IsType<FhirString>(obs.Value).Value);
        Assert.Single(context.Warnings);
    }

    [Fact]
    public void UnparseableRange_GoesIntoText()
    {
        var (obs, _) = Map("OBX|1|ST|5794-3^Hemoglobin [Presence] in Urine^LN||negative||negative");

        var range = Assert.Single(obs.ReferenceRange);
        Assert.Equal("negative", range.Text);
        Assert.Null(range.Low);
        Assert.Null(range.High);
    }

    [Theory]
    [InlineData(">60", 60.0, null)]
    [InlineData("<200", null, 200.0)]
    [InlineData("-2.0-2.0", -2.0, 2.0)]
    public void OneSidedAndSignedRanges(string v2, double? low, double? high)
    {
        var (obs, _) = Map($"OBX|1|NM|33914-3^eGFR^LN||75|mL/min/{{1.73_m2}}|{v2}");

        var range = Assert.Single(obs.ReferenceRange);
        Assert.Equal((decimal?)low, range.Low?.Value);
        Assert.Equal((decimal?)high, range.High?.Value);
        Assert.Null(range.Text);
    }

    [Theory]
    [InlineData("F", ObservationStatus.Final)]
    [InlineData("P", ObservationStatus.Preliminary)]
    [InlineData("C", ObservationStatus.Corrected)]
    [InlineData("X", ObservationStatus.Cancelled)]
    [InlineData("R", ObservationStatus.Unknown)]
    [InlineData("", ObservationStatus.Unknown)]
    public void Status_FromObx11(string v2, ObservationStatus expected)
    {
        var (obs, _) = Map($"OBX|1|NM|2345-7^Glucose^LN||95|mg/dL|||||{v2}");
        Assert.Equal(expected, obs.Status);
    }

    [Theory]
    [InlineData("L", "Low")]
    [InlineData("H", "High")]
    [InlineData("N", "Normal")]
    [InlineData("A", "Abnormal")]
    [InlineData("LL", "Critical low")]
    [InlineData("HH", "Critical high")]
    public void Interpretation_CommonCodes_GetDisplay(string code, string display)
    {
        var (obs, _) = Map($"OBX|1|NM|2345-7^Glucose^LN||95|mg/dL||{code}|||F");

        var coding = Assert.Single(obs.Interpretation).Coding.Single();
        Assert.Equal(CodeSystems.ObservationInterpretation, coding.System);
        Assert.Equal(code, coding.Code);
        Assert.Equal(display, coding.Display);
    }

    [Fact]
    public void Interpretation_OtherCode_HasNoDisplay()
    {
        var (obs, _) = Map("OBX|1|NM|2345-7^Glucose^LN||95|mg/dL||AA|||F");

        var coding = Assert.Single(obs.Interpretation).Coding.Single();
        Assert.Equal("AA", coding.Code);
        Assert.Null(coding.Display);
    }

    [Fact]
    public void Effective_FallsBackToObr7()
    {
        var (obs, _) = Map("OBX|1|NM|2345-7^Glucose^LN||95|mg/dL", obrDateTime: "20260715080000");
        Assert.Equal("2026-07-15T08:00:00-04:00", ((FhirDateTime)obs.Effective).Value);
    }
}

public class PatientMapperTests
{
    private static Patient Map(string pidLine) => MapWithContext(pidLine).Patient;

    private static (Patient Patient, MappingContext Context) MapWithContext(string pidLine)
    {
        var context = new MappingContext();
        var pid = Hl7Message.Parse("MSH|^~\\&|A|B|C|D|20261127||ORU^R01|1|P|2.5.1\r" + pidLine).Segments("PID").Single();
        return (PatientMapper.Map(pid, context), context);
    }

    [Fact]
    public void OneIdentifierPerPid3Repetition()
    {
        var patient = Map("PID|1||100456^^^SYNTH_HOSP^MR~999-00-1234^^^SSA^SS");

        Assert.Equal(
            [("100456", "urn:hl7v2:assigning-authority:SYNTH_HOSP", "MR"), ("999-00-1234", "urn:hl7v2:assigning-authority:SSA", "SS")],
            patient.Identifier.Select(i => (i.Value, i.System, i.Type.Coding.Single().Code)));
    }

    // HL7 v2-to-FHIR ConceptMap table-hl70001-to-administrative-gender.
    [Theory]
    [InlineData("F", AdministrativeGender.Female)]
    [InlineData("M", AdministrativeGender.Male)]
    [InlineData("O", AdministrativeGender.Other)]
    [InlineData("U", AdministrativeGender.Unknown)]
    [InlineData("A", AdministrativeGender.Other)]
    [InlineData("N", AdministrativeGender.Other)]
    [InlineData("f", AdministrativeGender.Female)]
    public void Gender_TableCodes_MapPerIgWithoutWarning(string v2, AdministrativeGender expected)
    {
        var (patient, context) = MapWithContext($"PID|1||1||Doe^J||19850412|{v2}");

        Assert.Equal(expected, patient.Gender);
        Assert.Empty(context.Warnings);
    }

    [Fact]
    public void Gender_CodeOutsideTable_IsUnknownWithWarning()
    {
        var (patient, context) = MapWithContext("PID|1||1||Doe^J||19850412|X");

        Assert.Equal(AdministrativeGender.Unknown, patient.Gender);
        Assert.Contains(context.Warnings, w => w.StartsWith("PID-8") && w.Contains("'X'"));
    }

    [Fact]
    public void Gender_Empty_IsLeftUnsetWithoutWarning()
    {
        var (patient, context) = MapWithContext("PID|1||1||Doe^J||19850412|");

        Assert.Null(patient.Gender);
        Assert.Empty(context.Warnings);
    }
}

public class DiagnosticReportMapperTests
{
    private static DiagnosticReport Map(string obrLine, string sendingFacility = "LAB", string receivingFacility = "HOSP",
        bool withMsh = true)
    {
        var message = Hl7Message.Parse(
            $"MSH|^~\\&|LABSYS|{sendingFacility}|EHR|{receivingFacility}|20261127||ORU^R01|1|P|2.5.1\r" + obrLine);
        var facilities = withMsh ? OrderFacilities.ForResult(message.Segments("MSH").Single()) : OrderFacilities.None;
        return DiagnosticReportMapper.Map(message.Segments("OBR").Single(), facilities, new MappingContext());
    }

    private static Identifier Identifier(DiagnosticReport report, string type) =>
        report.Identifier.Single(i => i.Type.Coding.Single().Code == type);

    [Fact]
    public void Identifiers_UseObrNamespace_WhenPresent()
    {
        var report = Map("OBR|1|ORD1^EHR_NS|LAB1^LAB_NS|58410-2^CBC^LN");

        Assert.Equal("urn:hl7v2:assigning-authority:EHR_NS", Identifier(report, "PLAC").System);
        Assert.Equal("urn:hl7v2:assigning-authority:LAB_NS", Identifier(report, "FILL").System);
    }

    [Fact]
    public void Identifiers_FallBackToMshFacilities()
    {
        var report = Map("OBR|1|ORD1|LAB1|58410-2^CBC^LN", sendingFacility: "SYNTH_LAB", receivingFacility: "SYNTH_HOSP");

        Assert.Equal("urn:hl7v2:placer:SYNTH_HOSP", Identifier(report, "PLAC").System);
        Assert.Equal("urn:hl7v2:filler:SYNTH_LAB", Identifier(report, "FILL").System);
    }

    [Fact]
    public void Identifiers_FallBackToMshHdNamespace()
    {
        // MSH-4 and MSH-6 are HD. Only the namespace ID (component 1) is used.
        var report = Map("OBR|1|ORD1|LAB1|58410-2^CBC^LN",
            sendingFacility: "SYNTH_LAB^2.16.840.1.113883.1^ISO", receivingFacility: "SYNTH_HOSP^1.2.3^ISO");

        Assert.Equal("urn:hl7v2:placer:SYNTH_HOSP", Identifier(report, "PLAC").System);
        Assert.Equal("urn:hl7v2:filler:SYNTH_LAB", Identifier(report, "FILL").System);
    }

    [Fact]
    public void Identifiers_MixNamespaceAndFallback()
    {
        var report = Map("OBR|1|ORD1|LAB1^LAB_NS|58410-2^CBC^LN", receivingFacility: "SYNTH_HOSP");

        Assert.Equal("urn:hl7v2:placer:SYNTH_HOSP", Identifier(report, "PLAC").System);
        Assert.Equal("urn:hl7v2:assigning-authority:LAB_NS", Identifier(report, "FILL").System);
    }

    [Fact]
    public void Identifiers_HaveNoSystem_WhenNamespaceAndFacilityAreEmpty()
    {
        var report = Map("OBR|1|ORD1|LAB1|58410-2^CBC^LN", sendingFacility: "", receivingFacility: "");

        Assert.All(report.Identifier, i => Assert.Null(i.System));
    }

    [Fact]
    public void Identifiers_HaveNoSystem_WithoutMsh()
    {
        var report = Map("OBR|1|ORD1|LAB1|58410-2^CBC^LN", withMsh: false);

        Assert.Equal(2, report.Identifier.Count);
        Assert.All(report.Identifier, i => Assert.Null(i.System));
    }
}
