using ToolGateway.Contracts;

namespace ToolGateway.Plugins.JobSync;

/// <summary>
/// Configuration for the JobSync plugin, controlling repository location and post-install behavior.
/// </summary>
public sealed class JobSyncConfig : IPluginConfig
{
    /// <inheritdoc />
    public bool Enabled { get; set; } = false;

    /// <inheritdoc />
    public string? RepositoryUrl { get; set; } = "https://github.com/Gsync/jobsync.git";

    /// <inheritdoc />
    public string? LocalPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".jobsync-repo");

    /// <inheritdoc />
    public string? Version { get; set; }

    /// <inheritdoc />
    public string? PostInstallCommand { get; set; } = "npm install";
}
