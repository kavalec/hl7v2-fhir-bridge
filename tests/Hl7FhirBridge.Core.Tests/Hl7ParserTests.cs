using Hl7FhirBridge.Core;

namespace Hl7FhirBridge.Core.Tests;

/// <summary>Parser behavior, using small inline messages. All data is synthetic.</summary>
public class Hl7ParserTests
{
    private const string StandardMsh = @"MSH|^~\&|SEND|FAC|RECV|FAC|20261127120000||ORU^R01^ORU_R01|MSG1|P|2.5.1";

    private static Hl7Message Parse(params string[] segments) => Hl7Message.Parse(string.Join("\r", segments));

    [Fact]
    public void CustomComponentDelimiter_IsReadFromMsh2()
    {
        var message = Parse(
            @"MSH|#~\&|SEND|FAC|RECV|FAC|20261127120000||ORU#R01#ORU_R01|MSG1|P|2.5.1",
            "PID|1||123||Doe#Jane#Marie^Jr");

        var pid = message.Segments("PID").Single();

        Assert.Equal('#', message.Delimiters.Component);
        Assert.Equal("ORU", message.Segments("MSH").Single().GetComponent(9, 1));
        Assert.Equal("Doe", pid.GetComponent(5, 1));
        Assert.Equal("Jane", pid.GetComponent(5, 2));
        Assert.Equal("Marie^Jr", pid.GetComponent(5, 3)); // '^' is ordinary text here
    }

    [Fact]
    public void CustomFieldSeparator_IsReadFromMsh1()
    {
        var message = Parse(
            @"MSH!^~\&!SEND!FAC!RECV!FAC!20261127120000!!ADT^A01^ADT_A01!MSG1!P!2.5.1",
            "PID!1!!123!!Doe^Jane|Pipe");

        var pid = message.Segments("PID").Single();

        Assert.Equal('!', message.Delimiters.Field);
        Assert.Equal("ADT^A01^ADT_A01", message.MessageType);
        Assert.Equal("Jane|Pipe", pid.GetComponent(5, 2));
    }

    [Fact]
    public void MissingMsh2_FallsBackToDefaultDelimiters()
    {
        var message = Parse(
            "MSH||SEND|FAC|RECV|FAC|20261127120000||ORU^R01^ORU_R01|MSG1|P|2.5.1",
            "PID|1||123||Doe^Jane");

        Assert.Equal(Hl7Delimiters.Default, message.Delimiters);
        Assert.Equal("Jane", message.Segments("PID").Single().GetComponent(5, 2));
    }

    [Fact]
    public void Msh1AndMsh2_ReturnLiteralValues()
    {
        var msh = Parse(StandardMsh).Segments("MSH").Single();

        Assert.Equal("|", msh.GetField(1));
        Assert.Equal(@"^~\&", msh.GetField(2));
        Assert.Equal(@"^~\&", msh.GetComponent(2, 1)); // not split on ^
        Assert.Equal("SEND", msh.GetField(3));
        Assert.Equal("ORU^R01^ORU_R01", msh.GetField(9));
    }

    [Fact]
    public void Repetitions_ReturnEachIdentifier()
    {
        var pid = Parse(StandardMsh, "PID|1||100456^^^SYNTH_HOSP^MR~999001234^^^SYNTH_PAYER^MB||Doe^Jane")
            .Segments("PID").Single();

        var ids = pid.GetRepetitions(3);

        Assert.Equal(2, ids.Count);
        Assert.Equal("100456", ids[0].GetComponent(1));
        Assert.Equal("SYNTH_HOSP", ids[0].GetComponent(4));
        Assert.Equal("MR", ids[0].GetComponent(5));
        Assert.Equal("999001234", ids[1].GetComponent(1));
        Assert.Equal("SYNTH_PAYER", ids[1].GetComponent(4));
        Assert.Equal("MB", ids[1].GetComponent(5));
        Assert.Equal("100456", pid.GetComponent(3, 1)); // segment-level accessors read the first repetition
    }

    [Fact]
    public void Subcomponents_AreSplitOnAmpersand()
    {
        var pid = Parse(StandardMsh, "PID|1||100456^^^SYNTH_HOSP&2.16.840.1.113883.19.5&ISO^MR")
            .Segments("PID").Single();

        Assert.Equal("SYNTH_HOSP", pid.GetSubcomponent(3, 4, 1));
        Assert.Equal("2.16.840.1.113883.19.5", pid.GetSubcomponent(3, 4, 2));
        Assert.Equal("ISO", pid.GetSubcomponent(3, 4, 3));
        Assert.Equal("SYNTH_HOSP&2.16.840.1.113883.19.5&ISO", pid.GetComponent(3, 4)); // composite stays raw
    }

    [Theory]
    [InlineData(@"A\F\B", "A|B")]
    [InlineData(@"A\S\B", "A^B")]
    [InlineData(@"A\T\B", "A&B")]
    [InlineData(@"A\R\B", "A~B")]
    [InlineData(@"A\E\B", @"A\B")]
    public void EscapeSequences_DecodeToDelimiters(string encoded, string expected)
    {
        var obx = Parse(StandardMsh, $"OBX|1|ST|CODE^Text^L||{encoded}").Segments("OBX").Single();

        Assert.Equal(expected, obx.GetField(5));
        Assert.Equal(expected, obx.GetComponent(5, 1));
        Assert.Equal("", obx.GetComponent(5, 2)); // an escaped delimiter does not split the value
    }

    [Fact]
    public void EscapeSequences_UseActiveDelimiters()
    {
        var obx = Parse(
                @"MSH|#~\&|SEND|FAC|RECV|FAC|20261127120000||ORU#R01#ORU_R01|MSG1|P|2.5.1",
                @"OBX|1|ST|CODE#Text#L||A\S\B")
            .Segments("OBX").Single();

        Assert.Equal("A#B", obx.GetField(5));
    }

    [Fact]
    public void UnsupportedEscapeSequences_ArePassedThroughUnchanged()
    {
        var obx = Parse(StandardMsh, @"OBX|1|FT|CODE^Text^L||Line one\.br\Line two \X41\ \H\bold\N\")
            .Segments("OBX").Single();

        Assert.Equal(@"Line one\.br\Line two \X41\ \H\bold\N\", obx.GetField(5));
    }

    [Fact]
    public void OutOfRange_ReturnsEmpty()
    {
        var message = Parse(StandardMsh, "PID|1||123||Doe^Jane");
        var pid = message.Segments("PID").Single();

        Assert.Equal("", pid.GetField(99));
        Assert.Equal("", pid.GetField(0));
        Assert.Equal("", pid.GetField(-1));
        Assert.Equal("", pid.GetField(2));             // present but empty
        Assert.Equal("", pid.GetComponent(5, 99));
        Assert.Equal("", pid.GetComponent(5, 0));
        Assert.Equal("", pid.GetComponent(99, 1));
        Assert.Equal("", pid.GetSubcomponent(5, 1, 99));
        Assert.Equal("", pid.GetSubcomponent(99, 99, 99));
        Assert.Empty(pid.GetRepetitions(99));
        Assert.Empty(message.Segments("ZZZ"));
        Assert.Equal("", Parse("PID|1||123").MessageType); // no MSH at all
    }
}
