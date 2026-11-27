namespace Hl7FhirBridge.Core;

/// <summary>
/// One segment. All accessors use 1-based HL7 numbering and return "" (or an empty list)
/// for anything absent or out of range. They never throw.
/// </summary>
public sealed class Hl7Segment
{
    // _fields[0] is field 1. For MSH that is MSH-1, the field separator itself.
    private readonly IReadOnlyList<Hl7Field> _fields;

    public string Name { get; }

    /// <summary>The highest field number present.</summary>
    public int FieldCount => _fields.Count;

    private Hl7Segment(string name, IReadOnlyList<Hl7Field> fields)
    {
        Name = name;
        _fields = fields;
    }

    internal static Hl7Segment Parse(string line, Hl7Delimiters d)
    {
        var parts = line.Split(d.Field);
        var name = parts[0];

        if (name == "MSH")
        {
            // "MSH|^~\&|A|B" splits to [MSH, ^~\&, A, B]. MSH-1 is the '|' itself, so
            // MSH-2 is parts[1] and MSH-n is parts[n-1]. MSH-1 and MSH-2 stay literal.
            var fields = new List<Hl7Field>(parts.Length)
            {
                Hl7Field.Literal(d.Field.ToString()),
            };
            if (parts.Length > 1) fields.Add(Hl7Field.Literal(parts[1]));
            fields.AddRange(parts.Skip(2).Select(p => Hl7Field.Parse(p, d)));
            return new Hl7Segment(name, fields);
        }

        return new Hl7Segment(name, parts.Skip(1).Select(p => Hl7Field.Parse(p, d)).ToList());
    }

    /// <summary>Field <paramref name="number"/> as an object, or <see cref="Hl7Field.Empty"/>.</summary>
    public Hl7Field Field(int number) =>
        number >= 1 && number <= _fields.Count ? _fields[number - 1] : Hl7Field.Empty;

    /// <summary>
    /// Field <paramref name="number"/>. Decoded if it is a single leaf value. Otherwise it is returned
    /// as raw text, with delimiters and escape sequences intact.
    /// </summary>
    public string GetField(int number) => Field(number).Value;

    /// <summary>Component <paramref name="component"/> of the first repetition of field <paramref name="field"/>.</summary>
    public string GetComponent(int field, int component) =>
        Field(field).Repetition(1).GetComponent(component);

    /// <summary>Subcomponent of a component in the first repetition of field <paramref name="field"/>.</summary>
    public string GetSubcomponent(int field, int component, int subcomponent) =>
        Field(field).Repetition(1).GetSubcomponent(component, subcomponent);

    /// <summary>Each repetition of field <paramref name="field"/>. Empty if the field is empty or missing.</summary>
    public IReadOnlyList<Hl7Repetition> GetRepetitions(int field) => Field(field).Repetitions;
}
