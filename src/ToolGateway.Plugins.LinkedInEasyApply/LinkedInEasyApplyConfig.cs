using ToolGateway.Contracts;

namespace ToolGateway.Plugins.LinkedInEasyApply;

/// <summary>
/// Configuration for the LinkedIn Easy Apply Bot plugin, controlling repository location and installation.
/// </summary>
public sealed class LinkedInEasyApplyConfig : IPluginConfig
{
    /// <inheritdoc />
    public bool Enabled { get; set; } = false;

    /// <inheritdoc />
    public string? RepositoryUrl { get; set; } = "https://github.com/nicolomantini/LinkedIn-Easy-Apply-Bot.git";

    /// <inheritdoc />
    public string? LocalPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".linkedin-easy-apply-repo");

    /// <inheritdoc />
    public string? Version { get; set; }

    /// <inheritdoc />
    public string? PostInstallCommand { get; set; } = "pip install -r requirements.txt";
}
