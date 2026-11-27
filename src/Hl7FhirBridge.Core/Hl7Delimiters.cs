namespace Hl7FhirBridge.Core;

/// <summary>
/// The five HL7 v2 delimiters, read from the MSH segment.
/// MSH-1 is the field separator; MSH-2 lists component, repetition, escape and subcomponent, in that order.
/// </summary>
public sealed record Hl7Delimiters(char Field, char Component, char Repetition, char Escape, char Subcomponent)
{
    /// <summary>The standard set: <c>|^~\&amp;</c>.</summary>
    public static Hl7Delimiters Default { get; } = new('|', '^', '~', '\\', '&');

    /// <summary>
    /// Reads delimiters from an MSH segment line. Anything absent falls back to the default,
    /// position by position, so a missing or truncated MSH-2 still yields a usable set.
    /// </summary>
    internal static Hl7Delimiters FromMshLine(string mshLine)
    {
        if (mshLine.Length < 4) return Default;

        var field = mshLine[3];
        var afterField = mshLine.AsSpan(4);
        var end = afterField.IndexOf(field);
        var encoding = end < 0 ? afterField : afterField[..end];

        // A fifth character (the v2.7 truncation character) may follow; it is ignored for now.
        return new Hl7Delimiters(
            field,
            encoding.Length > 0 ? encoding[0] : Default.Component,
            encoding.Length > 1 ? encoding[1] : Default.Repetition,
            encoding.Length > 2 ? encoding[2] : Default.Escape,
            encoding.Length > 3 ? encoding[3] : Default.Subcomponent);
    }

    /// <summary>MSH-2 as it would be written for this set.</summary>
    public string EncodingCharacters => string.Concat(Component, Repetition, Escape, Subcomponent);
}
