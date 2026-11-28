using Hl7FhirBridge.Core;
using Hl7FhirBridge.Core.Mapping;
using Hl7FhirBridge.Core.Server;
using Microsoft.Extensions.Configuration;

const string Usage = """
    Usage: Hl7FhirBridge.Cli <command> <path-to-hl7-file> [--server <base-url>]

    Commands:
      convert    Map the message to a FHIR R4 transaction Bundle and print it as JSON.
      validate   Map the message, then run Bundle/$validate on the FHIR server.
      post       Map the message, then post the Bundle to the FHIR server as a transaction.
      segments   Print the message type and segment list (no FHIR mapping).

    ORU^R01 and ORM^O01 are supported. The mapper is chosen from MSH-9.

    FHIR server URL, first match wins:
      --server <url>, then the FHIR_SERVER_URL environment variable, then FhirServer:BaseUrl in
      appsettings.json, then https://server.fire.ly/r4.
    """;

string[] commands = ["convert", "validate", "post", "segments"];

if (args.Length < 2 || !commands.Contains(args[0]))
{
    Console.Error.WriteLine(Usage);
    return 1;
}

var command = args[0];
string? path = null;
string? serverOption = null;
for (var i = 1; i < args.Length; i++)
{
    if (args[i] == "--server")
    {
        if (i + 1 >= args.Length) return Fail("--server needs a URL.");
        serverOption = args[++i];
    }
    else if (args[i].StartsWith("--", StringComparison.Ordinal))
    {
        return Fail($"Unknown option '{args[i]}'.\n\n{Usage}");
    }
    else if (path is null)
    {
        path = args[i];
    }
    else
    {
        return Fail($"Unexpected argument '{args[i]}'.\n\n{Usage}");
    }
}

if (path is null) return Fail(Usage);
if (!File.Exists(path)) return Fail($"File not found: {path}");

var message = Hl7Message.Parse(File.ReadAllText(path));

if (command == "segments")
{
    Console.WriteLine($"Message type (MSH-9): {(message.MessageType.Length > 0 ? message.MessageType : "(missing)")}");
    Console.WriteLine($"Segments ({message.AllSegments.Count}):");
    foreach (var name in message.SegmentNames) Console.WriteLine($"  {name}");
    return 0;
}

MappingResult mapped;
try
{
    mapped = MessageTypes.Map(message);
}
catch (ArgumentException ex)
{
    return Fail(ex.Message);
}

// Warnings go to stderr so stdout stays clean JSON or a clean table.
foreach (var warning in mapped.Warnings) Console.Error.WriteLine($"warning: {warning}");

if (command == "convert")
{
    Console.WriteLine(FhirJson.Serialize(mapped.Bundle));
    return 0;
}

Uri baseUrl;
try
{
    var configuration = new ConfigurationBuilder()
        .SetBasePath(AppContext.BaseDirectory)
        .AddJsonFile("appsettings.json", optional: true)
        .Build();
    baseUrl = FhirServerSettings.Resolve(
        serverOption,
        Environment.GetEnvironmentVariable(FhirServerSettings.EnvironmentVariable),
        configuration[FhirServerSettings.ConfigurationKey]);
}
catch (ArgumentException ex)
{
    return Fail(ex.Message);
}

using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
var client = new FhirServerClient(http, baseUrl);
Console.Error.WriteLine($"FHIR server: {client.BaseUrl}");

try
{
    if (command == "validate")
    {
        var report = await client.ValidateAsync(mapped.Bundle);
        Console.WriteLine($"Errors: {report.Errors}  Warnings: {report.Warnings}");
        foreach (var issue in report.Issues.Where(i => i.IsError || i.IsWarning)) Console.WriteLine($"  {issue}");
        return report.IsValid ? 0 : 2;
    }

    var results = await client.PostTransactionAsync(mapped.Bundle);
    PrintTable(results);
    return 0;
}
catch (FhirServerException ex)
{
    return Fail($"The server rejected the request. {ex.Message}");
}
catch (HttpRequestException ex)
{
    return Fail($"Could not reach {baseUrl}: {ex.Message}");
}
catch (TaskCanceledException)
{
    return Fail($"Timed out waiting for {baseUrl}.");
}

static void PrintTable(IReadOnlyList<TransactionEntryResult> results)
{
    string[] header = ["Resource", "Method", "Status", "Version", "Server ID"];
    var rows = results
        .Select(r => new[]
        {
            r.ResourceType,
            r.Method,
            r.Outcome == r.Status.ToString() ? r.Outcome : $"{r.Status} {r.Outcome}",
            r.Version ?? "-",
            r.ServerId ?? "(none)",
        })
        .ToList();
    var widths = Enumerable.Range(0, header.Length)
        .Select(c => rows.Select(r => r[c].Length).Append(header[c].Length).Max())
        .ToArray();

    string Line(string[] cells) => string.Join("  ", cells.Select((cell, c) => cell.PadRight(widths[c]))).TrimEnd();

    Console.WriteLine(Line(header));
    Console.WriteLine(Line(widths.Select(w => new string('-', w)).ToArray()));
    foreach (var row in rows) Console.WriteLine(Line(row));

    int Count(string outcome) => results.Count(r => r.Outcome == outcome);
    Console.WriteLine($"{results.Count} entries: {Count("created")} created, {Count("updated")} updated, {Count("existing")} already existed.");
}

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 1;
}
