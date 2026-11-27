namespace Hl7FhirBridge.Core;

/// <summary>
/// An HL7 v2 message: message > segments > fields > repetitions > components > subcomponents.
/// Delimiters come from the first MSH segment (defaults <c>|^~\&amp;</c> if there is none).
/// </summary>
public sealed class Hl7Message
{
    private static readonly string[] SegmentSeparators = ["\r\n", "\r", "\n"];

    public Hl7Delimiters Delimiters { get; }

    /// <summary>Every segment, in message order.</summary>
    public IReadOnlyList<Hl7Segment> AllSegments { get; }

    private Hl7Message(Hl7Delimiters delimiters, IReadOnlyList<Hl7Segment> segments)
    {
        Delimiters = delimiters;
        AllSegments = segments;
    }

    /// <summary>Segment names in message order, e.g. MSH, PID, OBR.</summary>
    public IEnumerable<string> SegmentNames => AllSegments.Select(s => s.Name);

    /// <summary>Every segment named <paramref name="name"/>, in order. Empty if there are none.</summary>
    public IReadOnlyList<Hl7Segment> Segments(string name) =>
        AllSegments.Where(s => s.Name == name).ToList();

    /// <summary>MSH-9 (message type) as raw text, e.g. "ORU^R01^ORU_R01", or "" if missing.</summary>
    public string MessageType =>
        AllSegments.FirstOrDefault(s => s.Name == "MSH")?.GetField(9) ?? string.Empty;

    public static Hl7Message Parse(string raw)
    {
        ArgumentNullException.ThrowIfNull(raw);

        var lines = raw
            .Split(SegmentSeparators, StringSplitOptions.None)
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .ToList();

        var msh = lines.FirstOrDefault(IsMshLine);
        var delimiters = msh is null ? Hl7Delimiters.Default : Hl7Delimiters.FromMshLine(msh);

        var segments = lines.Select(line => Hl7Segment.Parse(line, delimiters)).ToList();
        return new Hl7Message(delimiters, segments);
    }

    private static bool IsMshLine(string line) =>
        line.Length >= 4 && line.StartsWith("MSH", StringComparison.Ordinal);
}
