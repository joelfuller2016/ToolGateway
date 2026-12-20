using ToolGateway.Contracts;

namespace ToolGateway.Plugins.RxResume;

/// <summary>
/// Configuration for the Reactive Resume plugin, controlling Docker Compose lifecycle and connection settings.
/// </summary>
public sealed class RxResumeConfig : IPluginConfig
{
    /// <inheritdoc />
    public bool Enabled { get; set; } = false;

    /// <inheritdoc />
    public string? RepositoryUrl { get; set; } = "https://github.com/amruthpillai/reactive-resume.git";

    /// <inheritdoc />
    public string? LocalPath { get; set; }

    /// <inheritdoc />
    public string? Version { get; set; }

    /// <inheritdoc />
    public string? PostInstallCommand { get; set; }

    /// <inheritdoc />
    public string? DashboardUrl { get; set; } = "http://localhost:3010";

    /// <summary>
    /// Docker image for the RxResume app container.
    /// </summary>
    public string AppImage { get; set; } = "amruthpillai/reactive-resume:latest";

    /// <summary>
    /// Host port that maps to the container's internal port 3000.
    /// </summary>
    public int HostPort { get; set; } = 3010;

    /// <summary>
    /// Internal container port where RxResume listens.
    /// </summary>
    public int ContainerPort { get; set; } = 3000;

    /// <summary>
    /// Docker Compose project name prefix for all containers.
    /// </summary>
    public string ComposeProjectName { get; set; } = "rxresume";

    /// <summary>
    /// Whether to automatically start the Docker Compose stack when the plugin initializes.
    /// </summary>
    public bool ContainerAutoStart { get; set; } = false;

    /// <summary>
    /// Whether to pull the latest images on startup.
    /// </summary>
    public bool PullOnStart { get; set; } = true;

    /// <summary>
    /// Maximum time in seconds to wait for API operations.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 120;

    /// <summary>
    /// Host directory for persisting the Docker Compose file and data.
    /// </summary>
    public string DataDir { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".rxresume-data");

    /// <summary>
    /// PostgreSQL password for the internal database container.
    /// </summary>
    public string PostgresPassword { get; set; } = "postgres";

    /// <summary>
    /// Secret key for JWT authentication. Generate with: openssl rand -hex 32
    /// </summary>
    public string AuthSecret { get; set; } = "change-me-to-a-secure-secret-key-in-production";

    /// <summary>
    /// Browserless Chrome token for PDF rendering.
    /// </summary>
    public string BrowserlessToken { get; set; } = "1234567890";

    /// <summary>
    /// API key for authenticating RxResume API requests.
    /// Create one in the RxResume dashboard under Settings > API Keys.
    /// </summary>
    public string? ApiKey { get; set; }
}
