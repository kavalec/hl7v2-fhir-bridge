using System.Globalization;
using System.Text.RegularExpressions;
using Hl7.Fhir.Model;

namespace Hl7FhirBridge.Core.Mapping;

/// <summary>OBX to Observation. The subject reference is set by the caller.</summary>
public static partial class ObservationMapper
{
    private const string Number = @"[+-]?(?:\d+\.?\d*|\.\d+)";

    // Displays from the v3-ObservationInterpretation code system for the codes labs send most often.
    private static readonly Dictionary<string, string> InterpretationDisplays = new(StringComparer.Ordinal)
    {
        ["L"] = "Low",
        ["H"] = "High",
        ["N"] = "Normal",
        ["A"] = "Abnormal",
        ["LL"] = "Critical low",
        ["HH"] = "Critical high",
    };

    [GeneratedRegex($@"^\s*(?<low>{Number})\s*-\s*(?<high>{Number})\s*$")]
    private static partial Regex LowHigh();

    [GeneratedRegex($@"^\s*(?<op>[<>])=?\s*(?<value>{Number})\s*$")]
    private static partial Regex OneSided();

    /// <param name="obx">The OBX segment.</param>
    /// <param name="obrObservationDateTime">OBR-7 of the parent order, used when OBX-14 is empty.</param>
    /// <param name="context">Options and warnings.</param>
    public static Observation Map(Hl7Segment obx, string obrObservationDateTime, MappingContext context)
    {
        var setId = obx.GetField(1);
        var where = setId.Length > 0 ? $"OBX[{setId}]" : "OBX";

        var observation = new Observation
        {
            Status = V2Types.ResultStatus(obx.GetField(11),
                ObservationStatus.Final, ObservationStatus.Preliminary, ObservationStatus.Corrected,
                ObservationStatus.Cancelled, ObservationStatus.Unknown),
            Category = [V2Types.Concept(CodeSystems.ObservationCategory, "laboratory", "Laboratory")],
            // Null when OBX-3 is empty. That is warned below and FHIR validation rejects it, which is intended.
            Code = V2Types.CodeableConcept(obx.Field(3).Repetitions.FirstOrDefault() ?? Hl7Repetition.Empty)!,
        };

        if (observation.Code is null) context.Warn($"{where}: OBX-3 (observation identifier) is empty.");

        var units = obx.Field(6).Repetitions.FirstOrDefault() ?? Hl7Repetition.Empty;
        observation.Value = Value(obx, units, where, context);

        if (ReferenceRange(obx.GetField(7), units) is { } range) observation.ReferenceRange.Add(range);

        foreach (var flag in obx.GetRepetitions(8))
        {
            var code = flag.Value.Trim();
            if (code.Length > 0)
            {
                observation.Interpretation.Add(InterpretationDisplays.TryGetValue(code, out var display)
                    ? V2Types.Concept(CodeSystems.ObservationInterpretation, code, display)
                    : new CodeableConcept(CodeSystems.ObservationInterpretation, code));
            }
        }

        var effective = obx.GetField(14);
        if (effective.Length == 0) effective = obrObservationDateTime;
        if (effective.Length > 0)
        {
            var fhir = V2DateTime.ToFhirDateTime(effective, context.Options.DefaultTimeZone);
            if (fhir is null) context.Warn($"{where}: could not parse observation date/time '{effective}'.");
            else observation.Effective = new FhirDateTime(fhir);
        }

        return observation;
    }

    /// <summary>value[x] chosen by OBX-2.</summary>
    private static DataType? Value(Hl7Segment obx, Hl7Repetition units, string where, MappingContext context)
    {
        var repetitions = obx.GetRepetitions(5);
        if (repetitions.Count == 0) return null;

        var valueType = obx.GetField(2).Trim().ToUpperInvariant();
        var first = repetitions[0];

        switch (valueType)
        {
            case "NM":
                if (decimal.TryParse(first.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                {
                    return ToQuantity(number, units);
                }
                context.Warn($"{where}: OBX-2 is NM but OBX-5 '{first.Value}' is not a number. Mapped as valueString.");
                return new FhirString(first.Value);

            case "ST" or "TX" or "FT":
                return new FhirString(string.Join("\n", repetitions.Select(r => r.Value)));

            case "CWE" or "CE":
                return V2Types.CodeableConcept(first);

            default:
                context.Warn($"{where}: OBX-2 value type '{obx.GetField(2)}' is not mapped. Raw OBX-5 kept as valueString.");
                return new FhirString(obx.Field(5).Raw);
        }
    }

    /// <summary>
    /// OBX-7. "low-high" gives both bounds and "&gt;x" or "&lt;x" gives one. Anything else goes in text.
    /// </summary>
    internal static Observation.ReferenceRangeComponent? ReferenceRange(string v2, Hl7Repetition units)
    {
        if (v2.Trim().Length == 0) return null;

        var match = LowHigh().Match(v2);
        if (match.Success)
        {
            return new Observation.ReferenceRangeComponent
            {
                Low = ToQuantity(Parse(match.Groups["low"].Value), units),
                High = ToQuantity(Parse(match.Groups["high"].Value), units),
            };
        }

        match = OneSided().Match(v2);
        if (match.Success)
        {
            var bound = ToQuantity(Parse(match.Groups["value"].Value), units);
            return match.Groups["op"].Value == ">"
                ? new Observation.ReferenceRangeComponent { Low = bound }
                : new Observation.ReferenceRangeComponent { High = bound };
        }

        return new Observation.ReferenceRangeComponent { Text = v2.Trim() };
    }

    /// <summary>
    /// A Quantity with OBX-6 units. OBX-6.1 is the code and OBX-6.2 the display unit. The system comes from
    /// OBX-6.3, and UCUM is assumed when OBX-6.3 is empty.
    /// </summary>
    private static Quantity ToQuantity(decimal value, Hl7Repetition units)
    {
        var quantity = new Quantity { Value = value };
        var code = units.GetComponent(1);
        if (code.Length == 0) return quantity;

        var display = units.GetComponent(2);
        quantity.Code = code;
        quantity.Unit = display.Length > 0 ? display : code;
        quantity.System = CodeSystems.ToUri(units.GetComponent(3)) ?? CodeSystems.Ucum;
        return quantity;
    }

    private static decimal Parse(string s) => decimal.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>
    /// A stable identifier for one result, used for conditional create: system = the report's filler
    /// system, value = <c>&lt;filler number&gt;-&lt;OBX-3.1&gt;</c>, plus <c>-&lt;OBX-4&gt;</c> when a sub-ID
    /// is present. Returns null without a filler system and number, or without an OBX-3 code.
    /// </summary>
    public static Identifier? ResultIdentifier(Identifier? filler, Hl7Segment obx)
    {
        var code = obx.GetComponent(3, 1).Trim();
        if (filler?.System is not { Length: > 0 } system || filler.Value is not { Length: > 0 } number || code.Length == 0)
        {
            return null;
        }

        var subId = obx.GetField(4).Trim();
        return new Identifier
        {
            System = system,
            Value = subId.Length > 0 ? $"{number}-{code}-{subId}" : $"{number}-{code}",
        };
    }
}
