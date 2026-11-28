using Hl7FhirBridge.Core;
using Hl7FhirBridge.Core.Mapping;

var fhir = args.Contains("--fhir");
var paths = args.Where(a => a != "--fhir").ToList();

if (paths.Count != 1 || paths[0].StartsWith("--", StringComparison.Ordinal))
{
    Console.Error.WriteLine("Usage: Hl7FhirBridge.Cli [--fhir] <path-to-hl7-file>");
    Console.Error.WriteLine("  --fhir   Map an ORU^R01 message to a FHIR R4 transaction Bundle and print it as JSON.");
    return 1;
}

var path = paths[0];
if (!File.Exists(path))
{
    Console.Error.WriteLine($"File not found: {path}");
    return 1;
}

var message = Hl7Message.Parse(File.ReadAllText(path));

if (fhir)
{
    OruR01MappingResult result;
    try
    {
        result = new OruR01Mapper().Map(message);
    }
    catch (ArgumentException ex)
    {
        Console.Error.WriteLine(ex.Message);
        return 1;
    }

    // Warnings go to stderr so stdout stays valid JSON.
    foreach (var warning in result.Warnings)
    {
        Console.Error.WriteLine($"warning: {warning}");
    }
    Console.WriteLine(FhirJson.Serialize(result.Bundle));
    return 0;
}

Console.WriteLine($"Message type (MSH-9): {(message.MessageType.Length > 0 ? message.MessageType : "(missing)")}");
Console.WriteLine($"Segments ({message.AllSegments.Count}):");
foreach (var name in message.SegmentNames)
{
    Console.WriteLine($"  {name}");
}

return 0;
