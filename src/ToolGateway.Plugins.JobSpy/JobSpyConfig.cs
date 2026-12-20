using ToolGateway.Contracts;

namespace ToolGateway.Plugins.JobSpy;

/// <summary>
/// Configuration for the JobSpy plugin, controlling daemon behavior, Python environment, and proxy settings.
/// </summary>
public sealed class JobSpyConfig : IPluginConfig
{
    /// <inheritdoc />
    public bool Enabled { get; set; } = false;

    /// <inheritdoc />
    public string? RepositoryUrl { get; set; } = "https://github.com/speedyapply/JobSpy.git";

    /// <inheritdoc />
    public string? LocalPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".jobspy-repo");

    /// <inheritdoc />
    public string? Version { get; set; }

    /// <inheritdoc />
    public string? PostInstallCommand { get; set; } = "pip install -e .";

    /// <summary>Default discovery site when a request does not select sites explicitly.</summary>
    public string DefaultSites { get; set; } = "indeed";

    /// <summary>
    /// TCP port the JobSpy FastAPI daemon listens on.
    /// </summary>
    public int DaemonPort { get; set; } = 8765;

    /// <summary>
    /// Whether to automatically start the daemon when the plugin initializes.
    /// </summary>
    public bool DaemonAutoStart { get; set; } = false;

    /// <summary>
    /// Maximum time in seconds to wait for a scrape operation to complete.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 120;

    /// <summary>
    /// Path to the Python executable. When null the plugin will attempt auto-detection.
    /// </summary>
    public string? PythonPath { get; set; }

    /// <summary>
    /// Optional proxy URL to pass through to JobSpy for scraping requests.
    /// </summary>
    public string? ProxyUrl { get; set; }

    /// <summary>
    /// Whether to create and use a Python virtual environment for isolation.
    /// </summary>
    public bool UseVenv { get; set; } = true;
}
