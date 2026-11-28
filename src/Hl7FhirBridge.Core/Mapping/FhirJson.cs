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

    public static string Serialize(Resource resource, bool pretty = true) =>
        JsonSerializer.Serialize(resource, pretty ? PrettyOptions : CompactOptions);

    /// <summary>Parses FHIR JSON. The SDK checks structure while parsing and throws on errors.</summary>
    public static T Deserialize<T>(string json) where T : Resource =>
        JsonSerializer.Deserialize<T>(json, CompactOptions)!;
}
