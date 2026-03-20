namespace ToolGateway.Plugins.OpenCli.Models;

/// <summary>
/// Request payload to explore a website and generate an OpenCLI manifest.
/// </summary>
/// <param name="Url">URL of the website to explore.</param>
/// <param name="SiteName">Short identifier to assign to the discovered site.</param>
public sealed record ExploreRequest(
    string Url,
    string SiteName);
