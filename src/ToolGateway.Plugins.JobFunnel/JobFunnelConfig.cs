using ToolGateway.Contracts;

namespace ToolGateway.Plugins.JobFunnel;

/// <summary>
/// Configuration for the JobFunnel plugin, controlling repository location and installation.
/// </summary>
public sealed class JobFunnelConfig : IPluginConfig
{
    /// <inheritdoc />
    public bool Enabled { get; set; } = false;

    /// <inheritdoc />
    public string? RepositoryUrl { get; set; } = "https://github.com/PaulMcInnis/JobFunnel.git";

    /// <inheritdoc />
    public string? LocalPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".jobfunnel-repo");

    /// <inheritdoc />
    public string? Version { get; set; }

    /// <inheritdoc />
    public string? PostInstallCommand { get; set; } = "pip install -e .";
}
