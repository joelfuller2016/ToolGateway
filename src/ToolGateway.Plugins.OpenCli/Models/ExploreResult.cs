namespace ToolGateway.Plugins.OpenCli.Models;

/// <summary>
/// Result of exploring a website for OpenCLI command generation.
/// </summary>
/// <param name="Manifest">Generated site manifest content.</param>
/// <param name="Endpoints">Discovered API or page endpoints.</param>
/// <param name="Capabilities">Detected interaction capabilities (forms, APIs, etc.).</param>
/// <param name="AuthStrategy">Authentication strategy the site appears to use.</param>
public sealed record ExploreResult(
    string Manifest,
    IReadOnlyList<string> Endpoints,
    IReadOnlyList<string> Capabilities,
    string AuthStrategy);
