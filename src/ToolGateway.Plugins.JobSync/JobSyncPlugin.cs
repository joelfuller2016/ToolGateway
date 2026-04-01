using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.JobSync.Instructions;

namespace ToolGateway.Plugins.JobSync;

/// <summary>
/// Gateway plugin that integrates JobSync — a self-hosted AI job application tracker
/// with resume review, job matching, and application analytics.
/// </summary>
public sealed class JobSyncPlugin : PluginBase<JobSyncConfig>
{
    public JobSyncPlugin(ILogger<JobSyncPlugin> logger) : base(logger)
    {
    }

    /// <inheritdoc />
    public override PluginMetadata Metadata { get; } = new(
        Name: "jobsync",
        DisplayName: "JobSync",
        Description: "Self-hosted AI job application tracker with resume review, job matching, and application analytics",
        Version: "1.0.0",
        RepositoryUrl: "https://github.com/Gsync/jobsync",
        Author: "Gsync",
        Tags: ["jobs", "tracker", "ai", "resume", "analytics", "dashboard", "next.js"]);

    /// <inheritdoc />
    public override void RegisterServices(IServiceCollection services)
    {
        // No-op: this is a documentation-focused plugin.
        // No service layer or daemon — JobSync runs independently as a Next.js app.
    }

    /// <inheritdoc />
    public override void RegisterRoutes(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/jobsync")
            .WithTags("JobSync");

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
                Note = "JobSync runs independently as a Next.js application. " +
                       "ToolGateway can clone and update the repo. " +
                       "Start the app with: cd " + (config.LocalPath ?? "~/.jobsync-repo") + " && npm run dev"
            });
        })
        .WithName("GetJobSyncStatus")
        .WithDescription("Returns the plugin status and local repository path information");
    }

    /// <inheritdoc />
    public override IReadOnlyList<PluginInstruction> GetInstructions() =>
        JobSyncInstructions.GetAll();
}
