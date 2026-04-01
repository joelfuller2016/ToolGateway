using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.LinkedInJobsScraper.Instructions;

namespace ToolGateway.Plugins.LinkedInJobsScraper;

/// <summary>
/// Gateway plugin that integrates py-linkedin-jobs-scraper — a deep LinkedIn job scraper
/// using headless Chromium with event-driven real-time data streaming.
/// </summary>
public sealed class LinkedInJobsScraperPlugin : PluginBase<LinkedInJobsScraperConfig>
{
    public LinkedInJobsScraperPlugin(ILogger<LinkedInJobsScraperPlugin> logger) : base(logger)
    {
    }

    /// <inheritdoc />
    public override PluginMetadata Metadata { get; } = new(
        Name: "linkedin-jobs-scraper",
        DisplayName: "LinkedIn Jobs Scraper",
        Description: "Deep LinkedIn job scraper using headless Chromium with event-driven real-time data streaming",
        Version: "1.0.0",
        RepositoryUrl: "https://github.com/spinlud/py-linkedin-jobs-scraper",
        Author: "spinlud",
        Tags: ["linkedin", "scraping", "jobs", "playwright", "chromium", "real-time"]);

    /// <inheritdoc />
    public override void RegisterServices(IServiceCollection services)
    {
        // No-op: this is a documentation-focused plugin.
        // No service layer or daemon — the scraper is used as a Python library independently.
    }

    /// <inheritdoc />
    public override void RegisterRoutes(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/linkedin-jobs-scraper")
            .WithTags("LinkedIn Jobs Scraper");

        group.MapGet("/status", (HttpContext ctx) =>
        {
            var config = Config;
            return Results.Ok(new
            {
                Plugin = Metadata.Name,
                DisplayName = Metadata.DisplayName,
                Status = Status.ToString(),
                RepositoryUrl = config.RepositoryUrl,
                LocalPath = config.LocalPath,
                RepoExists = !string.IsNullOrWhiteSpace(config.LocalPath)
                    && Directory.Exists(config.LocalPath),
                GitRepoExists = !string.IsNullOrWhiteSpace(config.LocalPath)
                    && Directory.Exists(Path.Combine(config.LocalPath!, ".git")),
                Note = "py-linkedin-jobs-scraper is a Python library used independently. " +
                       "ToolGateway can clone and update the repo. " +
                       "Install with: pip install -e . inside " + (config.LocalPath ?? "~/.linkedin-jobs-scraper-repo")
            });
        })
        .WithName("GetLinkedInJobsScraperStatus")
        .WithDescription("Returns the plugin status and local repository path information");
    }

    /// <inheritdoc />
    public override IReadOnlyList<PluginInstruction> GetInstructions() =>
        LinkedInJobsScraperInstructions.GetAll();
}
