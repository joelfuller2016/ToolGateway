using System.Text.Json;
using CliWrap;
using CliWrap.Buffered;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.JobOps.Instructions;
using ToolGateway.Plugins.JobOps.Models;

namespace ToolGateway.Plugins.JobOps;

/// <summary>
/// Gateway plugin that integrates job-ops — AI-powered job hunting pipeline with scraping,
/// scoring, resume tailoring, and email tracking, running as a Docker container.
/// </summary>
public sealed class JobOpsPlugin : PluginBase<JobOpsConfig>
{
    private JobOpsDockerDaemon? _daemon;

    public JobOpsPlugin(ILogger<JobOpsPlugin> logger, JobOpsDockerDaemon daemon) : base(logger)
    {
        _daemon = daemon;
    }

    /// <inheritdoc />
    public override string? DashboardUrl => $"http://localhost:{Config.HostPort}";

    /// <inheritdoc />
    public override bool IsDashboardReachable => _daemon?.IsRunning ?? false;

    /// <inheritdoc />
    public override PluginMetadata Metadata { get; } = new(
        Name: "jobops",
        DisplayName: "JobOps",
        Description: "AI-powered job hunting pipeline: scraping, scoring, resume tailoring, email tracking (Docker)",
        Version: "1.0.0",
        RepositoryUrl: "https://github.com/DaKheera47/job-ops.git",
        Author: "DaKheera47",
        Tags: ["jobs", "scraping", "ai-scoring", "resume", "email-tracking", "docker", "pipeline"]);

    /// <inheritdoc />
    public override void RegisterServices(IServiceCollection services)
    {
        // No-op: services registered in Program.cs before Build()
    }

    /// <inheritdoc />
    public override void RegisterRoutes(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/jobops")
            .WithTags("JobOps");

        // ── Container management ──────────────────────────────

        group.MapGet("/status", (JobOpsDockerDaemon daemon) =>
        {
            var status = daemon.GetStatus();
            return Results.Ok(new
            {
                status.IsRunning,
                status.HostPort,
                status.ContainerId,
                status.ImageVersion,
                status.ContainerState,
                DockerAvailable = daemon.DockerAvailable,
                LastError = daemon.LastError
            });
        })
        .WithName("GetJobOpsStatus")
        .WithDescription("Returns the container and plugin status");

        group.MapPost("/restart", async (JobOpsDockerDaemon daemon, CancellationToken ct) =>
        {
            await daemon.RestartAsync(ct);
            return Results.Ok(new { Restarted = true });
        })
        .WithName("RestartJobOps")
        .WithDescription("Restarts the job-ops Docker container");

        group.MapPost("/pull", async (JobOpsDockerDaemon daemon, IOptions<JobOpsConfig> cfg, CancellationToken ct) =>
        {
            try
            {
                var result = await Cli.Wrap("docker")
                    .WithArguments(["pull", cfg.Value.DockerImage])
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteBufferedAsync(ct);

                if (result.ExitCode == 0)
                {
                    await daemon.RestartAsync(ct);
                    return Results.Ok(new { Pulled = true, Restarted = true, Output = result.StandardOutput.Trim() });
                }
                return Results.UnprocessableEntity(new { Pulled = false, Error = result.StandardError });
            }
            catch (Exception ex)
            {
                return Results.UnprocessableEntity(new { Pulled = false, Error = ex.Message });
            }
        })
        .WithName("PullJobOps")
        .WithDescription("Pulls the latest job-ops image and restarts the container");

        group.MapGet("/logs", async (IOptions<JobOpsConfig> cfg, CancellationToken ct, int? tail) =>
        {
            try
            {
                var result = await Cli.Wrap("docker")
                    .WithArguments(["logs", cfg.Value.ContainerName, "--tail", (tail ?? 100).ToString()])
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteBufferedAsync(ct);

                return Results.Ok(new
                {
                    Stdout = result.StandardOutput,
                    Stderr = result.StandardError
                });
            }
            catch (Exception ex)
            {
                return Results.UnprocessableEntity(new { Error = ex.Message });
            }
        })
        .WithName("GetJobOpsLogs")
        .WithDescription("Returns recent container logs");

        // ── Health ────────────────────────────────────────────

        group.MapGet("/health", async (JobOpsService svc, CancellationToken ct) =>
        {
            var health = await svc.GetHealthAsync(ct);
            return health is not null
                ? Results.Ok(health)
                : Results.StatusCode(503);
        })
        .WithName("GetJobOpsHealth")
        .WithDescription("Checks if the job-ops instance is healthy");

        // ── Jobs ──────────────────────────────────────────────

        group.MapGet("/jobs", async (
            JobOpsService svc,
            CancellationToken ct,
            string? status,
            string? source,
            string? search,
            int? limit,
            int? offset,
            string? sortBy,
            string? sortOrder) =>
        {
            var result = await svc.GetJobsAsync(
                status, source, search,
                limit ?? 50, offset ?? 0,
                sortBy ?? "discoveredAt", sortOrder ?? "desc", ct);
            return Results.Ok(result);
        })
        .WithName("ListJobOpsJobs")
        .WithDescription("Lists jobs with optional filtering and pagination");

        group.MapGet("/jobs/{jobId}", async (string jobId, JobOpsService svc, CancellationToken ct) =>
        {
            var job = await svc.GetJobAsync(jobId, ct);
            return job is not null ? Results.Ok(job) : Results.NotFound();
        })
        .WithName("GetJobOpsJob")
        .WithDescription("Gets a single job by ID");

        group.MapPatch("/jobs/{jobId}", async (string jobId, HttpRequest req, JobOpsService svc, CancellationToken ct) =>
        {
            using var doc = await JsonDocument.ParseAsync(req.Body, cancellationToken: ct);
            var status = doc.RootElement.GetProperty("status").GetString();
            if (string.IsNullOrWhiteSpace(status))
                return Results.BadRequest(new { error = "status is required" });

            var success = await svc.UpdateJobStatusAsync(jobId, status, ct);
            return success ? Results.Ok(new { updated = true }) : Results.UnprocessableEntity();
        })
        .WithName("UpdateJobOpsJobStatus")
        .WithDescription("Updates a job's status");

        group.MapDelete("/jobs/{jobId}", async (string jobId, JobOpsService svc, CancellationToken ct) =>
        {
            var success = await svc.DeleteJobAsync(jobId, ct);
            return success ? Results.Ok(new { deleted = true }) : Results.NotFound();
        })
        .WithName("DeleteJobOpsJob")
        .WithDescription("Deletes a job");

        // ── Pipeline ──────────────────────────────────────────

        group.MapPost("/pipeline/run", async (PipelineRunRequest request, JobOpsService svc, CancellationToken ct) =>
        {
            var result = await svc.StartPipelineRunAsync(request, ct);
            return result is not null ? Results.Ok(result) : Results.UnprocessableEntity();
        })
        .WithName("RunJobOpsPipeline")
        .WithDescription("Starts a scrape + score + tailor pipeline");

        group.MapPost("/pipeline/cancel", async (JobOpsService svc, CancellationToken ct) =>
        {
            var success = await svc.CancelPipelineAsync(ct);
            return success ? Results.Ok(new { cancelled = true }) : Results.UnprocessableEntity();
        })
        .WithName("CancelJobOpsPipeline")
        .WithDescription("Cancels a running pipeline");

        group.MapGet("/pipeline/runs", async (JobOpsService svc, CancellationToken ct) =>
        {
            var runs = await svc.GetPipelineRunsAsync(ct);
            return Results.Ok(runs);
        })
        .WithName("ListJobOpsPipelineRuns")
        .WithDescription("Lists pipeline run history");

        // ── Profile ───────────────────────────────────────────

        group.MapGet("/profile", async (JobOpsService svc, CancellationToken ct) =>
        {
            var profile = await svc.GetProfileAsync(ct);
            return profile is not null ? Results.Ok(profile) : Results.NotFound();
        })
        .WithName("GetJobOpsProfile")
        .WithDescription("Gets the user profile/resume status");

        // ── Settings ──────────────────────────────────────────

        group.MapGet("/settings", async (JobOpsService svc, CancellationToken ct) =>
        {
            var settings = await svc.GetSettingsAsync(ct);
            return settings is not null ? Results.Ok(settings) : Results.NotFound();
        })
        .WithName("GetJobOpsSettings")
        .WithDescription("Gets all job-ops settings");

        group.MapPatch("/settings", async (HttpRequest req, JobOpsService svc, CancellationToken ct) =>
        {
            using var doc = await JsonDocument.ParseAsync(req.Body, cancellationToken: ct);
            var success = await svc.UpdateSettingsAsync(doc.RootElement, ct);
            return success ? Results.Ok(new { updated = true }) : Results.UnprocessableEntity();
        })
        .WithName("UpdateJobOpsSettings")
        .WithDescription("Updates job-ops settings");

        // ── Email Tracking ────────────────────────────────────

        group.MapGet("/email/integrations", async (JobOpsService svc, CancellationToken ct) =>
        {
            var integrations = await svc.GetEmailIntegrationsAsync(ct);
            return integrations is not null ? Results.Ok(integrations) : Results.NotFound();
        })
        .WithName("GetJobOpsEmailIntegrations")
        .WithDescription("Gets email tracking integrations");

        group.MapPost("/email/sync", async (JobOpsService svc, CancellationToken ct) =>
        {
            var success = await svc.TriggerEmailSyncAsync(ct);
            return success ? Results.Ok(new { syncing = true }) : Results.UnprocessableEntity();
        })
        .WithName("TriggerJobOpsEmailSync")
        .WithDescription("Triggers a manual email sync");

        group.MapGet("/email/inbox", async (JobOpsService svc, CancellationToken ct) =>
        {
            var inbox = await svc.GetTrackingInboxAsync(ct);
            return inbox is not null ? Results.Ok(inbox) : Results.NotFound();
        })
        .WithName("GetJobOpsTrackingInbox")
        .WithDescription("Gets the tracking inbox with classified emails");

        // ── Extractors ────────────────────────────────────────

        group.MapGet("/extractors/health", async (JobOpsService svc, CancellationToken ct) =>
        {
            var health = await svc.GetExtractorHealthAsync(ct);
            return health is not null ? Results.Ok(health) : Results.NotFound();
        })
        .WithName("GetJobOpsExtractorHealth")
        .WithDescription("Gets extractor health status");

        // ── Dashboard redirect ────────────────────────────────

        group.MapGet("/dashboard", (IOptions<JobOpsConfig> cfg) =>
        {
            return Results.Redirect($"http://localhost:{cfg.Value.HostPort}");
        })
        .WithName("JobOpsDashboard")
        .WithDescription("Redirects to the job-ops web dashboard");
    }

    /// <inheritdoc />
    public override IReadOnlyList<PluginInstruction> GetInstructions() =>
        JobOpsInstructions.GetAll();
}
