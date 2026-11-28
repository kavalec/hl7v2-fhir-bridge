namespace Hl7FhirBridge.Core.Server;

public static class FhirServerSettings
{
    public const string DefaultBaseUrl = "https://server.fire.ly/r4";

    /// <summary>The environment variable that overrides appsettings.json.</summary>
    public const string EnvironmentVariable = "FHIR_SERVER_URL";

    /// <summary>The appsettings.json key.</summary>
    public const string ConfigurationKey = "FhirServer:BaseUrl";

    /// <summary>
    /// Picks the base URL in this order: <c>--server</c>, then <c>FHIR_SERVER_URL</c>, then appsettings.json,
    /// then the default. Blank values are skipped. Throws when the chosen value isn't an absolute http(s) URL.
    /// </summary>
    public static Uri Resolve(string? commandLine, string? environment, string? configured)
    {
        var (value, source) =
            !string.IsNullOrWhiteSpace(commandLine) ? (commandLine, "--server")
            : !string.IsNullOrWhiteSpace(environment) ? (environment, EnvironmentVariable)
            : !string.IsNullOrWhiteSpace(configured) ? (configured, ConfigurationKey)
            : (DefaultBaseUrl, "default");

        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            throw new ArgumentException($"FHIR server URL from {source} is not an absolute http(s) URL: '{value}'.");
        }
        return uri;
    }
}
