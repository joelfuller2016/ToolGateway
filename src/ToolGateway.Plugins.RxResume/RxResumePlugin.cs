using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.RxResume.Instructions;
using ToolGateway.Plugins.RxResume.Models;

namespace ToolGateway.Plugins.RxResume;

/// <summary>
/// Gateway plugin for Reactive Resume — open-source resume builder with PDF export,
/// running as a Docker Compose stack (app + PostgreSQL + Browserless + SeaweedFS).
/// </summary>
public sealed class RxResumePlugin : PluginBase<RxResumeConfig>
{
    private readonly RxResumeComposeDaemon? _daemon;

    public RxResumePlugin(ILogger<RxResumePlugin> logger, RxResumeComposeDaemon daemon) : base(logger)
    {
        _daemon = daemon;
    }

    /// <inheritdoc />
    public override string? DashboardUrl => $"http://localhost:{Config.HostPort}";

    /// <inheritdoc />
    public override bool IsDashboardReachable => _daemon?.IsRunning ?? false;

    public override PluginMetadata Metadata { get; } = new(
        Name: "rxresume",
        DisplayName: "Reactive Resume",
        Description: "Open-source resume builder with AI, PDF export, and privacy-first design (Docker Compose)",
        Version: "1.0.0",
        RepositoryUrl: "https://github.com/amruthpillai/reactive-resume.git",
        Author: "Amruth Pillai",
        Tags: ["resume", "pdf", "builder", "ats", "docker", "privacy", "ai"]);

    public override void RegisterServices(IServiceCollection services) { }

    public override void RegisterRoutes(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/rxresume").WithTags("Reactive Resume");

        // ── Stack management ──────────────────────────────────

        group.MapGet("/status", (RxResumeComposeDaemon daemon) =>
        {
            var status = daemon.GetStatus();
            return Results.Ok(new
            {
                status.IsRunning,
                status.HostPort,
                status.ContainerCount,
                status.AppContainerState,
                DockerAvailable = daemon.DockerAvailable,
                status.Error
            });
        })
        .WithName("GetRxResumeStatus")
        .WithDescription("Returns the Compose stack status");

        group.MapPost("/restart", async (RxResumeComposeDaemon daemon, CancellationToken ct) =>
        {
            await daemon.RestartAsync(ct);
            return Results.Ok(new { Restarted = true });
        })
        .WithName("RestartRxResume")
        .WithDescription("Restarts the entire Docker Compose stack");

        group.MapGet("/logs", async (RxResumeComposeDaemon daemon, CancellationToken ct, int? tail) =>
        {
            var logs = await daemon.GetLogsAsync(tail ?? 100, ct);
            return Results.Ok(new { Logs = logs });
        })
        .WithName("GetRxResumeLogs")
        .WithDescription("Returns recent stack logs");

        // ── Health ────────────────────────────────────────────

        group.MapGet("/health", async (RxResumeService svc, CancellationToken ct) =>
        {
            var health = await svc.GetHealthAsync(ct);
            return health is not null ? Results.Ok(health) : Results.StatusCode(503);
        })
        .WithName("GetRxResumeHealth")
        .WithDescription("Checks if the RxResume instance is healthy");

        // ── Resumes CRUD ──────────────────────────────────────

        group.MapGet("/resumes", async (RxResumeService svc, CancellationToken ct) =>
        {
            var resumes = await svc.ListResumesAsync(ct);
            return Results.Ok(new { resumes, total = resumes.Count });
        })
        .WithName("ListRxResumes")
        .WithDescription("Lists all resumes for the authenticated user");

        group.MapGet("/resumes/{id}", async (string id, RxResumeService svc, CancellationToken ct) =>
        {
            var resume = await svc.GetResumeAsync(id, ct);
            return resume is not null ? Results.Ok(resume) : Results.NotFound();
        })
        .WithName("GetRxResume")
        .WithDescription("Gets a single resume with full data");

        group.MapPost("/resumes", async (CreateResumeRequest request, RxResumeService svc, CancellationToken ct) =>
        {
            var resume = await svc.CreateResumeAsync(request, ct);
            return resume is not null ? Results.Ok(resume) : Results.UnprocessableEntity();
        })
        .WithName("CreateRxResume")
        .WithDescription("Creates a new resume");

        group.MapPost("/resumes/{id}/duplicate", async (string id, RxResumeService svc, CancellationToken ct) =>
        {
            var resume = await svc.DuplicateResumeAsync(id, ct: ct);
            return resume is not null ? Results.Ok(resume) : Results.UnprocessableEntity();
        })
        .WithName("DuplicateRxResume")
        .WithDescription("Duplicates an existing resume");

        group.MapDelete("/resumes/{id}", async (string id, RxResumeService svc, CancellationToken ct) =>
        {
            var success = await svc.DeleteResumeAsync(id, ct);
            return success ? Results.Ok(new { deleted = true }) : Results.NotFound();
        })
        .WithName("DeleteRxResume")
        .WithDescription("Deletes a resume");

        group.MapPost("/resumes/{id}/lock", async (string id, HttpRequest req, RxResumeService svc, CancellationToken ct) =>
        {
            using var doc = await JsonDocument.ParseAsync(req.Body, cancellationToken: ct);
            var isLocked = doc.RootElement.GetProperty("isLocked").GetBoolean();
            var success = await svc.SetLockedAsync(id, isLocked, ct);
            return success ? Results.Ok(new { locked = isLocked }) : Results.UnprocessableEntity();
        })
        .WithName("SetRxResumeLocked")
        .WithDescription("Locks or unlocks a resume");

        // ── PDF Export ────────────────────────────────────────

        group.MapGet("/resumes/{id}/pdf", async (string id, RxResumeService svc, CancellationToken ct) =>
        {
            var result = await svc.ExportPdfAsync(id, ct);
            return result is not null ? Results.Ok(result) : Results.UnprocessableEntity(new { error = "PDF generation failed" });
        })
        .WithName("ExportRxResumePdf")
        .WithDescription("Exports a resume as PDF and returns a download URL");

        group.MapGet("/resumes/{id}/screenshot", async (string id, RxResumeService svc, CancellationToken ct) =>
        {
            var result = await svc.GetScreenshotAsync(id, ct);
            return result is not null ? Results.Ok(result) : Results.NotFound();
        })
        .WithName("GetRxResumeScreenshot")
        .WithDescription("Gets a resume screenshot URL");

        // ── Statistics ────────────────────────────────────────

        group.MapGet("/resumes/{id}/statistics", async (string id, RxResumeService svc, CancellationToken ct) =>
        {
            var stats = await svc.GetStatisticsAsync(id, ct);
            return stats is not null ? Results.Ok(stats) : Results.NotFound();
        })
        .WithName("GetRxResumeStatistics")
        .WithDescription("Gets view/download statistics for a resume");

        // ── Tags ──────────────────────────────────────────────

        group.MapGet("/tags", async (RxResumeService svc, CancellationToken ct) =>
        {
            var tags = await svc.ListTagsAsync(ct);
            return Results.Ok(new { tags });
        })
        .WithName("ListRxResumeTags")
        .WithDescription("Lists all unique resume tags");

        // ── Dashboard redirect ────────────────────────────────

        group.MapGet("/dashboard", (IOptions<RxResumeConfig> cfg) =>
            Results.Redirect($"http://localhost:{cfg.Value.HostPort}"))
        .WithName("RxResumeDashboard")
        .WithDescription("Redirects to the Reactive Resume web UI");
    }

    public override IReadOnlyList<PluginInstruction> GetInstructions() =>
        RxResumeInstructions.GetAll();
}
