using System.Text.Json;
using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;

namespace Hl7FhirBridge.Core.Mapping;

/// <summary>FHIR R4 JSON serialization using the Firely SDK's System.Text.Json converters.</summary>
public static class FhirJson
{
    private static readonly JsonSerializerOptions PrettyOptions =
        new JsonSerializerOptions().ForFhir(ModelInfo.ModelInspector).Pretty();

    private static readonly JsonSerializerOptions CompactOptions =
        new JsonSerializerOptions().ForFhir(ModelInfo.ModelInspector);

    private static readonly JsonSerializerOptions LenientOptions =
        new JsonSerializerOptions().ForFhir(ModelInfo.ModelInspector).UsingMode(DeserializationMode.Recoverable);

    public static string Serialize(Resource resource, bool pretty = true) =>
        JsonSerializer.Serialize(resource, pretty ? PrettyOptions : CompactOptions);

    /// <summary>Parses FHIR JSON. The SDK checks structure while parsing and throws on errors.</summary>
    public static T Deserialize<T>(string json) where T : Resource =>
        JsonSerializer.Deserialize<T>(json, CompactOptions)!;

    /// <summary>
    /// Parses FHIR JSON from a server. Minor problems such as an unknown element or a code from a newer
    /// version are tolerated, so a slightly non-conformant response still gives its status and issues.
    /// Returns null when the text is not FHIR JSON at all.
    /// </summary>
    public static Resource? TryDeserializeLenient(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Resource>(json, LenientOptions);
        }
        catch (DeserializationFailedException ex)
        {
            return ex.PartialResult as Resource;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
