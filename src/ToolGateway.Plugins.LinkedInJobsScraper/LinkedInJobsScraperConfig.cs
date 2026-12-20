using ToolGateway.Contracts;

namespace ToolGateway.Plugins.LinkedInJobsScraper;

/// <summary>
/// Configuration for the LinkedIn Jobs Scraper plugin, controlling repository location and post-install behavior.
/// </summary>
public sealed class LinkedInJobsScraperConfig : IPluginConfig
{
    /// <inheritdoc />
    public bool Enabled { get; set; } = false;

    /// <inheritdoc />
    public string? RepositoryUrl { get; set; } = "https://github.com/spinlud/py-linkedin-jobs-scraper.git";

    /// <inheritdoc />
    public string? LocalPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".linkedin-jobs-scraper-repo");

    /// <inheritdoc />
    public string? Version { get; set; }

    /// <inheritdoc />
    public string? PostInstallCommand { get; set; } = "pip install -e .";
}
