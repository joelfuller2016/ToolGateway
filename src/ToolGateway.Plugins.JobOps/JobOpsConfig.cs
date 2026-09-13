using ToolGateway.Contracts;

namespace ToolGateway.Plugins.JobOps;

/// <summary>
/// Configuration for the JobOps plugin, controlling Docker container lifecycle and connection settings.
/// </summary>
public sealed class JobOpsConfig : IPluginConfig
{
    /// <inheritdoc />
    public bool Enabled { get; set; } = false;

    /// <inheritdoc />
    public string? RepositoryUrl { get; set; } = "https://github.com/DaKheera47/job-ops.git";

    /// <inheritdoc />
    public string? LocalPath { get; set; }

    /// <inheritdoc />
    public string? Version { get; set; }

    /// <inheritdoc />
    public string? PostInstallCommand { get; set; }

    /// <summary>
    /// Docker image to run. Defaults to the official GHCR image.
    /// </summary>
    public string DockerImage { get; set; } = "ghcr.io/dakheera47/job-ops:latest";

    /// <summary>
    /// Docker container name for lifecycle management.
    /// </summary>
    public string ContainerName { get; set; } = "jobops";

    /// <summary>
    /// Host port that maps to the container's internal port.
    /// </summary>
    public int HostPort { get; set; } = 3005;

    /// <summary>
    /// Internal container port where job-ops listens.
    /// </summary>
    public int ContainerPort { get; set; } = 3001;

    /// <summary>
    /// Whether to automatically start the Docker container when the plugin initializes.
    /// </summary>
    public bool ContainerAutoStart { get; set; } = false;

    /// <summary>
    /// Whether to pull the latest image on startup.
    /// </summary>
    public bool PullOnStart { get; set; } = true;

    /// <summary>
    /// Maximum time in seconds to wait for API operations to complete.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 120;

    /// <summary>
    /// Host directory to bind-mount as /app/data for SQLite and PDF persistence.
    /// Defaults to ~/.jobops-data.
    /// </summary>
    public string DataDir { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".jobops-data");

    /// <summary>
    /// Optional path to a .env file to pass into the container.
    /// </summary>
    public string? EnvFilePath { get; set; }

    /// <summary>
    /// Optional Basic Auth username for job-ops write endpoints.
    /// </summary>
    public string? BasicAuthUser { get; set; }

    /// <summary>
    /// Optional Basic Auth password for job-ops write endpoints.
    /// </summary>
    public string? BasicAuthPassword { get; set; }

    /// <inheritdoc />
    public string? DashboardUrl { get; set; } = "http://localhost:3005";
}
