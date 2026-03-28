using ToolGateway.Contracts;

namespace ToolGateway.Plugins.FlareSolverr;

/// <summary>
/// Configuration for the FlareSolverr plugin, controlling the proxy endpoint, timeouts, and binary management.
/// </summary>
public sealed class FlareSolverrConfig : IPluginConfig
{
    /// <inheritdoc />
    public bool Enabled { get; set; } = true;

    /// <inheritdoc />
    public string? RepositoryUrl { get; set; }

    /// <inheritdoc />
    public string? LocalPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".flaresolverr");

    /// <inheritdoc />
    public string? Version { get; set; }

    /// <inheritdoc />
    public string? PostInstallCommand { get; set; }

    /// <summary>
    /// Base URL of the FlareSolverr service.
    /// </summary>
    public string BaseUrl { get; set; } = "http://localhost:8191";

    /// <summary>
    /// Maximum time in seconds to wait for a solve request to complete.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 60;

    /// <summary>
    /// Whether to automatically start the FlareSolverr binary when the plugin initializes.
    /// </summary>
    public bool AutoStart { get; set; } = true;

    /// <summary>
    /// Run the browser in headless mode.
    /// </summary>
    public bool Headless { get; set; } = true;
}
