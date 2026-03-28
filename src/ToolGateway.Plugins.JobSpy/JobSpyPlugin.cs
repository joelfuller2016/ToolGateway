using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.JobSpy.Instructions;
using ToolGateway.Plugins.JobSpy.Models;

namespace ToolGateway.Plugins.JobSpy;

/// <summary>
/// Gateway plugin that integrates JobSpy - multi-site job scraping from Indeed, LinkedIn, Glassdoor, and more.
/// </summary>
public sealed class JobSpyPlugin : PluginBase<JobSpyConfig>
{
    public JobSpyPlugin(ILogger<JobSpyPlugin> logger) : base(logger)
    {
    }

    /// <inheritdoc />
    public override PluginMetadata Metadata { get; } = new(
        Name: "jobspy",
        DisplayName: "JobSpy",
        Description: "Multi-site job scraping from Indeed, LinkedIn, Glassdoor, and 5 more sites",
        Version: "1.0.0",
        RepositoryUrl: "https://github.com/speedyapply/JobSpy.git",
        Author: "speedyapply",
        Tags: ["jobs", "scraping", "indeed", "linkedin", "glassdoor"]);

    /// <inheritdoc />
    /// <remarks>
    /// Services are registered manually in Program.cs before Build() because
    /// DI registration must happen before the service provider is created.
    /// This method is intentionally empty to avoid duplicate registrations.
    /// </remarks>
    public override void RegisterServices(IServiceCollection services)
    {
        // No-op: JobSpyService, JobSpyDaemon, and HostedService are registered
        // in Program.cs before Build(). See the "JobSpy plugin services" section.
    }

    /// <inheritdoc />
    public override void RegisterRoutes(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/jobspy")
            .WithTags("JobSpy");

        group.MapPost("/scrape", async (JobSearchRequest request, JobSpyService svc, CancellationToken ct) =>
        {
            var result = await svc.ScrapeAsync(request, ct);
            return result.Error is null
                ? Results.Ok(result)
                : Results.UnprocessableEntity(result);
        })
        .WithName("ScrapeJobs")
        .WithDescription("Scrapes job listings from configured sites based on search criteria");

        group.MapGet("/sites", async (JobSpyService svc, CancellationToken ct) =>
        {
            var sites = await svc.GetSupportedSitesAsync(ct);
            return Results.Ok(new { sites });
        })
        .WithName("GetSupportedSites")
        .WithDescription("Returns the list of supported job sites");

        group.MapGet("/status", async (JobSpyService svc, JobSpyDaemon daemon, CancellationToken ct) =>
        {
            var status = await svc.GetStatusAsync(ct);
            return Results.Ok(new
            {
                status.IsRunning,
                status.Port,
                ProcessId = daemon.ProcessId,
                PythonVersion = daemon.PythonVersion,
                status.JobSpyVersion,
                Installed = daemon.IsInstalled,
                InstallError = daemon.InstallError
            });
        })
        .WithName("GetJobSpyStatus")
        .WithDescription("Returns the current daemon and installation status");

        group.MapPost("/update", async (JobSpyService svc, CancellationToken ct) =>
        {
            var output = await svc.UpdateFromGitAsync(ct);
            return Results.Ok(new { output });
        })
        .WithName("UpdateJobSpy")
        .WithDescription("Updates the local JobSpy repository via git pull and pip install");

        group.MapPost("/restart", async (JobSpyDaemon daemon, CancellationToken ct) =>
        {
            await daemon.RestartAsync(ct);
            return Results.Ok(new { Restarted = true });
        })
        .WithName("RestartJobSpyDaemon")
        .WithDescription("Restarts the JobSpy daemon process");

        group.MapPost("/install", async (JobSpyDaemon daemon, CancellationToken ct) =>
        {
            var success = await daemon.ReinstallAsync(ct);
            return success
                ? Results.Ok(new { Installed = true, PythonVersion = daemon.PythonVersion })
                : Results.UnprocessableEntity(new { Installed = false, Error = daemon.InstallError });
        })
        .WithName("InstallJobSpy")
        .WithDescription("Installs or reinstalls the JobSpy Python environment and dependencies");
    }

    /// <inheritdoc />
    public override IReadOnlyList<PluginInstruction> GetInstructions() =>
        JobSpyInstructions.GetAll();
}
