namespace Hl7FhirBridge.Core;

// Hierarchy below the segment: field > repetitions > components > subcomponents.
//
// Each level has Raw (the encoded text exactly as received) and Value.
// Value is the decoded leaf when that level holds a single leaf. When the level has structure
// (more than one repetition, component or subcomponent), Value is Raw, because decoding a
// composite would turn \S\ into ^ and make it impossible to tell apart from a real delimiter.
//
// Every accessor is 1-based to match HL7 numbering and returns "" or an empty list for
// anything absent or out of range. None of them throw.

/// <summary>One field of a segment, possibly repeating.</summary>
public sealed class Hl7Field
{
    public static Hl7Field Empty { get; } = new(string.Empty, []);

    public string Raw { get; }

    /// <summary>Each repetition, in order. Empty when the field is empty or missing.</summary>
    public IReadOnlyList<Hl7Repetition> Repetitions { get; }

    public string Value => Repetitions.Count == 1 ? Repetitions[0].Value : Raw;

    private Hl7Field(string raw, IReadOnlyList<Hl7Repetition> repetitions)
    {
        Raw = raw;
        Repetitions = repetitions;
    }

    internal static Hl7Field Parse(string raw, Hl7Delimiters d) =>
        raw.Length == 0
            ? Empty
            : new Hl7Field(raw, raw.Split(d.Repetition).Select(r => Hl7Repetition.Parse(r, d)).ToList());

    /// <summary>A field taken literally, with no splitting or unescaping (MSH-1 and MSH-2).</summary>
    internal static Hl7Field Literal(string raw) =>
        new(raw, [Hl7Repetition.Literal(raw)]);

    internal Hl7Repetition Repetition(int number) =>
        number >= 1 && number <= Repetitions.Count ? Repetitions[number - 1] : Hl7Repetition.Empty;
}

/// <summary>One occurrence of a field.</summary>
public sealed class Hl7Repetition
{
    public static Hl7Repetition Empty { get; } = new(string.Empty, [Hl7Component.Empty]);

    public string Raw { get; }

    public IReadOnlyList<Hl7Component> Components { get; }

    public string Value => Components.Count == 1 ? Components[0].Value : Raw;

    private Hl7Repetition(string raw, IReadOnlyList<Hl7Component> components)
    {
        Raw = raw;
        Components = components;
    }

    internal static Hl7Repetition Parse(string raw, Hl7Delimiters d) =>
        new(raw, raw.Split(d.Component).Select(c => Hl7Component.Parse(c, d)).ToList());

    internal static Hl7Repetition Literal(string raw) =>
        new(raw, [Hl7Component.Literal(raw)]);

    public Hl7Component Component(int number) =>
        number >= 1 && number <= Components.Count ? Components[number - 1] : Hl7Component.Empty;

    /// <summary>Component <paramref name="component"/> of this repetition, or "".</summary>
    public string GetComponent(int component) => Component(component).Value;

    /// <summary>Subcomponent <paramref name="subcomponent"/> of component <paramref name="component"/>, or "".</summary>
    public string GetSubcomponent(int component, int subcomponent) =>
        Component(component).GetSubcomponent(subcomponent);
}

/// <summary>One component of a repetition. Its subcomponents are the decoded leaf values.</summary>
public sealed class Hl7Component
{
    public static Hl7Component Empty { get; } = new(string.Empty, [string.Empty]);

    public string Raw { get; }

    /// <summary>Decoded leaf values, in order. Always holds at least one entry.</summary>
    public IReadOnlyList<string> Subcomponents { get; }

    public string Value => Subcomponents.Count == 1 ? Subcomponents[0] : Raw;

    private Hl7Component(string raw, IReadOnlyList<string> subcomponents)
    {
        Raw = raw;
        Subcomponents = subcomponents;
    }

    internal static Hl7Component Parse(string raw, Hl7Delimiters d) =>
        new(raw, raw.Split(d.Subcomponent).Select(s => Hl7Escape.Decode(s, d)).ToList());

    internal static Hl7Component Literal(string raw) => new(raw, [raw]);

    /// <summary>Subcomponent <paramref name="number"/>, decoded, or "".</summary>
    public string GetSubcomponent(int number) =>
        number >= 1 && number <= Subcomponents.Count ? Subcomponents[number - 1] : string.Empty;
}
