namespace Hl7FhirBridge.Core;

/// <summary>
/// A minimal HL7 v2 message: an ordered list of segments split on '|'.
/// Components (^), repetitions (~) and escapes (\) are not parsed yet.
/// </summary>
public sealed class Hl7Message
{
    private static readonly string[] SegmentSeparators = ["\r\n", "\r", "\n"];

    public IReadOnlyList<Hl7Segment> Segments { get; }

    private Hl7Message(IReadOnlyList<Hl7Segment> segments) => Segments = segments;

    /// <summary>Segment names in message order, e.g. MSH, PID, OBR.</summary>
    public IEnumerable<string> SegmentNames => Segments.Select(s => s.Name);

    /// <summary>MSH-9 (message type) as raw text, e.g. "ORU^R01^ORU_R01". Null if missing.</summary>
    public string? MessageType => Segments.FirstOrDefault(s => s.Name == "MSH")?.GetField(9);

    public static Hl7Message Parse(string raw)
    {
        ArgumentNullException.ThrowIfNull(raw);

        var segments = raw
            .Split(SegmentSeparators, StringSplitOptions.None)
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .Select(line => new Hl7Segment(line.Split('|')))
            .ToList();

        return new Hl7Message(segments);
    }
}

public sealed class Hl7Segment
{
    /// <summary>Raw split on '|'. Index 0 is the segment name.</summary>
    public IReadOnlyList<string> Fields { get; }

    public string Name => Fields[0];

    internal Hl7Segment(string[] fields) => Fields = fields;

    /// <summary>
    /// Returns field <paramref name="number"/> using HL7 numbering, or null if it is absent.
    /// In MSH the '|' after the name is MSH-1, so MSH-n is at split index n-1.
    /// In every other segment, field n is at split index n.
    /// </summary>
    public string? GetField(int number)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);

        if (Name == "MSH")
        {
            if (number == 1) return "|";
            number -= 1;
        }

        return number < Fields.Count ? Fields[number] : null;
    }
}
