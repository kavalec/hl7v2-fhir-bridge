using Hl7FhirBridge.Core;

namespace Hl7FhirBridge.Core.Tests;

public class SampleMessageTests
{
    private static Hl7Message LoadSample(string fileName) =>
        Hl7Message.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", fileName)));

    [Fact]
    public void OrmO01NewOrder_ParsesSegmentsAndMessageType()
    {
        var message = LoadSample("orm_o01_new_order.hl7");

        Assert.Equal(["MSH", "PID", "PV1", "ORC", "OBR"], message.SegmentNames);
        Assert.Equal("ORM^O01^ORM_O01", message.MessageType);
    }

    [Fact]
    public void OruR01BmpNormal_ParsesSegmentsAndMessageType()
    {
        var message = LoadSample("oru_r01_bmp_normal.hl7");

        Assert.Equal(["MSH", "PID", "PV1", "ORC", "OBR", "OBX", "OBX", "OBX"], message.SegmentNames);
        Assert.Equal("ORU^R01^ORU_R01", message.MessageType);
    }

    [Fact]
    public void OruR01CbcAbnormal_ParsesSegmentsAndMessageType()
    {
        var message = LoadSample("oru_r01_cbc_abnormal.hl7");

        Assert.Equal(["MSH", "PID", "PV1", "ORC", "OBR", "OBX", "OBX", "OBX"], message.SegmentNames);
        Assert.Equal("ORU^R01^ORU_R01", message.MessageType);
    }
}
