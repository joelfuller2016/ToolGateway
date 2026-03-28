using ToolGateway.Contracts;

namespace ToolGateway.Plugins.OpenCli;

/// <summary>
/// Configuration for the OpenCLI plugin, controlling daemon behavior, timeouts, and repository location.
/// </summary>
public sealed class OpenCliConfig : IPluginConfig
{
    /// <inheritdoc />
    public bool Enabled { get; set; } = true;

    /// <inheritdoc />
    public string? RepositoryUrl { get; set; } = "https://github.com/jackwener/opencli.git";

    /// <inheritdoc />
    public string? LocalPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".opencli-repo");

    /// <inheritdoc />
    public string? Version { get; set; }

    /// <inheritdoc />
    public string? PostInstallCommand { get; set; } = "npm install --production";

    /// <summary>
    /// TCP port the OpenCLI daemon listens on.
    /// </summary>
    public int DaemonPort { get; set; } = 19825;

    /// <summary>
    /// Whether to automatically start the daemon when the plugin initializes.
    /// </summary>
    public bool DaemonAutoStart { get; set; } = true;

    /// <summary>
    /// Maximum time in seconds to wait for a CLI command to complete.
    /// </summary>
    public int CommandTimeoutSeconds { get; set; } = 120;

    /// <summary>
    /// Path to the Node.js executable. When null the plugin will attempt auto-detection.
    /// </summary>
    public string? NodePath { get; set; }
}
