using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.JobFunnel.Instructions;

namespace ToolGateway.Plugins.JobFunnel;

/// <summary>
/// Gateway plugin that provides documentation and local repository management for JobFunnel.
/// Full ToolGateway integration is not yet active — this plugin clones the repo locally and serves docs.
/// </summary>
public sealed class JobFunnelPlugin : PluginBase<JobFunnelConfig>
{
    public JobFunnelPlugin(ILogger<JobFunnelPlugin> logger) : base(logger)
    {
    }

    /// <inheritdoc />
    public override PluginMetadata Metadata { get; } = new(
        Name: "jobfunnel",
        DisplayName: "JobFunnel",
        Description: "Multi-site job scraper with CSV export, deduplication, and configurable delay-based anti-blocking",
        Version: "1.0.0",
        RepositoryUrl: "https://github.com/PaulMcInnis/JobFunnel",
        Author: "PaulMcInnis",
        Tags: ["jobs", "scraping", "indeed", "linkedin", "glassdoor", "csv", "deduplication"]);

    /// <inheritdoc />
    public override void RegisterServices(IServiceCollection services)
    {
        // Documentation-only plugin: no additional services required.
    }

    /// <inheritdoc />
    public override void RegisterRoutes(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/jobfunnel")
            .WithTags("JobFunnel");

        group.MapGet("/status", () =>
        {
            var localPath = Config.LocalPath ?? string.Empty;
            var installed = !string.IsNullOrWhiteSpace(localPath)
                && Directory.Exists(Path.Combine(localPath, ".git"));

            return Results.Ok(new
            {
                Plugin = Metadata.Name,
                Status = Status.ToString(),
                RepositoryUrl = Config.RepositoryUrl,
                LocalPath = localPath,
                Installed = installed
            });
        })
        .WithName("GetJobFunnelStatus")
        .WithDescription("Returns the plugin status, repository path, and whether the repo has been cloned locally");
    }

    /// <inheritdoc />
    public override IReadOnlyList<PluginInstruction> GetInstructions() =>
        JobFunnelInstructions.GetAll();
}
