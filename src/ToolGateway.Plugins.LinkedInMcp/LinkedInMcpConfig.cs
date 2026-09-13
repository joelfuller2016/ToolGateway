using ToolGateway.Contracts;

namespace ToolGateway.Plugins.LinkedInMcp;

/// <summary>
/// Configuration for the LinkedIn MCP Server plugin, controlling repository location and installation.
/// </summary>
public sealed class LinkedInMcpConfig : IPluginConfig
{
    /// <inheritdoc />
    public bool Enabled { get; set; } = false;

    /// <inheritdoc />
    public string? RepositoryUrl { get; set; } = "https://github.com/stickerdaniel/linkedin-mcp-server.git";

    /// <inheritdoc />
    public string? LocalPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".linkedin-mcp-repo");

    /// <inheritdoc />
    public string? Version { get; set; }

    /// <inheritdoc />
    public string? PostInstallCommand { get; set; } = "pip install -r requirements.txt";
}
