using Hl7FhirBridge.Core;

if (args.Length != 1)
{
    Console.Error.WriteLine("Usage: Hl7FhirBridge.Cli <path-to-hl7-file>");
    return 1;
}

var path = args[0];
if (!File.Exists(path))
{
    Console.Error.WriteLine($"File not found: {path}");
    return 1;
}

var message = Hl7Message.Parse(File.ReadAllText(path));

Console.WriteLine($"Message type (MSH-9): {message.MessageType ?? "(missing)"}");
Console.WriteLine($"Segments ({message.Segments.Count}):");
foreach (var name in message.SegmentNames)
{
    Console.WriteLine($"  {name}");
}

return 0;
