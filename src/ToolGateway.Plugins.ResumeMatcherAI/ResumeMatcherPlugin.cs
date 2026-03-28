using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ResumeMatcherAI.Instructions;
using ToolGateway.Plugins.ResumeMatcherAI.Models;

namespace ToolGateway.Plugins.ResumeMatcherAI;

/// <summary>
/// Gateway plugin that provides AI-powered resume scoring, keyword extraction,
/// and resume improvement via ZeroRouter's OpenAI-compatible API.
/// </summary>
public sealed class ResumeMatcherPlugin : PluginBase<ResumeMatcherConfig>
{
    public ResumeMatcherPlugin(ILogger<ResumeMatcherPlugin> logger) : base(logger)
    {
    }

    /// <inheritdoc />
    public override PluginMetadata Metadata { get; } = new(
        Name: "resume-matcher-ai",
        DisplayName: "Resume Matcher AI",
        Description: "AI-powered resume scoring, keyword extraction, and improvement via ZeroRouter",
        Version: "1.0.0",
        RepositoryUrl: null,
        Author: null,
        Tags: ["ai", "resume", "ats", "matching", "jobs"]);

    /// <inheritdoc />
    /// <remarks>
    /// Services are registered manually in Program.cs before Build() because
    /// DI registration must happen before the service provider is created.
    /// This method is intentionally empty to avoid duplicate registrations.
    /// </remarks>
    public override void RegisterServices(IServiceCollection services)
    {
        // No-op: ResumeMatcherService is registered in Program.cs before Build().
        // See the "Resume Matcher AI plugin services" section.
    }

    /// <inheritdoc />
    public override void RegisterRoutes(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/resume-matcher")
            .WithTags("ResumeMatcherAI");

        group.MapPost("/score", async Task<IResult> (ScoreRequest request, ResumeMatcherService svc, CancellationToken ct) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(request.ResumeText))
                    return Results.BadRequest(new { Error = "ResumeText is required." });
                if (string.IsNullOrWhiteSpace(request.JobDescription))
                    return Results.BadRequest(new { Error = "JobDescription is required." });

                var result = await svc.ScoreResumeAsync(request, ct);
                return Results.Ok(result);
            }
            catch (HttpRequestException)
            {
                return Results.StatusCode(503);
            }
            catch (InvalidOperationException ex)
            {
                return Results.UnprocessableEntity(new { Error = ex.Message });
            }
        })
        .WithName("ScoreResume")
        .WithDescription("Scores a resume against a job description (0-100) with keyword analysis");

        group.MapPost("/keywords", async Task<IResult> (KeywordsRequest request, ResumeMatcherService svc, CancellationToken ct) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(request.JobDescription))
                    return Results.BadRequest(new { Error = "JobDescription is required." });

                var result = await svc.ExtractKeywordsAsync(request, ct);
                return Results.Ok(result);
            }
            catch (HttpRequestException)
            {
                return Results.StatusCode(503);
            }
            catch (InvalidOperationException ex)
            {
                return Results.UnprocessableEntity(new { Error = ex.Message });
            }
        })
        .WithName("ExtractKeywords")
        .WithDescription("Extracts ATS keywords from a job description categorized by type");

        group.MapPost("/improve", async Task<IResult> (ImproveRequest request, ResumeMatcherService svc, CancellationToken ct) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(request.ResumeText))
                    return Results.BadRequest(new { Error = "ResumeText is required." });
                if (string.IsNullOrWhiteSpace(request.JobDescription))
                    return Results.BadRequest(new { Error = "JobDescription is required." });

                var result = await svc.ImproveResumeAsync(request, ct);
                return Results.Ok(result);
            }
            catch (HttpRequestException)
            {
                return Results.StatusCode(503);
            }
            catch (InvalidOperationException ex)
            {
                return Results.UnprocessableEntity(new { Error = ex.Message });
            }
        })
        .WithName("ImproveResume")
        .WithDescription("Improves a resume to better match a job description with optional focus area");

        group.MapGet("/status", async (ResumeMatcherService svc, IOptions<ResumeMatcherConfig> config, CancellationToken ct) =>
        {
            var isAvailable = await svc.IsZeroRouterAvailableAsync(ct);
            var cfg = config.Value;
            return Results.Ok(new
            {
                ZeroRouterAvailable = isAvailable,
                ZeroRouterUrl = cfg.ZeroRouterUrl,
                Model = cfg.Model,
                Temperature = cfg.Temperature,
                TimeoutSeconds = cfg.TimeoutSeconds
            });
        })
        .WithName("GetResumeMatcherStatus")
        .WithDescription("Returns ZeroRouter connectivity status and plugin configuration");
    }

    /// <inheritdoc />
    public override IReadOnlyList<PluginInstruction> GetInstructions() =>
        ResumeMatcherInstructions.GetAll();
}
