using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.SelfImprover.Instructions;
using ToolGateway.Plugins.SelfImprover.Models;

namespace ToolGateway.Plugins.SelfImprover;

/// <summary>
/// Gateway plugin providing AI-powered self-improvement capabilities: self-refine loops,
/// reflection, evaluation, learning, memory, prompt evolution, and research via ZeroRouter.
/// </summary>
public sealed class SelfImproverPlugin : PluginBase<SelfImproverConfig>
{
    public SelfImproverPlugin(ILogger<SelfImproverPlugin> logger) : base(logger)
    {
    }

    /// <inheritdoc />
    public override PluginMetadata Metadata { get; } = new(
        Name: "self-improver",
        DisplayName: "Self-Improver AI",
        Description: "AI-powered self-improvement: refine loops, reflection, learning, prompt evolution, and research via ZeroRouter",
        Version: "1.0.0",
        RepositoryUrl: null,
        Author: null,
        Tags: ["ai", "self-improvement", "learning", "research"]);

    /// <inheritdoc />
    /// <remarks>
    /// Services are registered manually in Program.cs before Build() because
    /// DI registration must happen before the service provider is created.
    /// This method is intentionally empty to avoid duplicate registrations.
    /// </remarks>
    public override void RegisterServices(IServiceCollection services)
    {
        // No-op: SelfImproverService and ISelfImproverDataService are registered
        // in Program.cs before Build(). See the "Self-Improver plugin services" section.
    }

    /// <inheritdoc />
    public override void RegisterRoutes(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/self-improver")
            .WithTags("SelfImproverAI")
            .AddEndpointFilter(async (context, next) =>
            {
                try { return await next(context); }
                catch (OperationCanceledException) when (!context.HttpContext.RequestAborted.IsCancellationRequested)
                {
                    return Results.Json(new { error = "Workflow request deadline exceeded." }, statusCode: 504);
                }
            });

        // ── POST /refine ──────────────────────────────────────────────
        group.MapPost("/refine", async Task<IResult> (
            RefineRequest request,
            SelfImproverService svc,
            CancellationToken ct) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(request.Input))
                    return Results.BadRequest(new { Error = "Input is required." });

                var result = await svc.RefineAsync(request, ct);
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
        .WithName("SelfRefine")
        .WithDescription("Self-refine loop: generate, critique, and iteratively improve output");

        // ── POST /reflect ─────────────────────────────────────────────
        group.MapPost("/reflect", async Task<IResult> (
            ReflectRequest request,
            SelfImproverService svc,
            CancellationToken ct) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(request.Error))
                    return Results.BadRequest(new { Error = "Error description is required." });

                var result = await svc.ReflectAsync(request, ct);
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
        .WithName("Reflect")
        .WithDescription("Generate a self-reflection on a failure with root cause analysis");

        // ── GET /reflections ──────────────────────────────────────────
        group.MapGet("/reflections", async Task<IResult> (
            string? appName,
            string? taskType,
            int? limit,
            SelfImproverService svc,
            CancellationToken ct) =>
        {
            try
            {
                var results = await svc.GetReflectionsAsync(appName, taskType, limit ?? 50, ct);
                return Results.Ok(results);
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message);
            }
        })
        .WithName("ListReflections")
        .WithDescription("List reflections with optional appName and taskType filters");

        // ── POST /evaluate ────────────────────────────────────────────
        group.MapPost("/evaluate", async Task<IResult> (
            EvaluateRequest request,
            SelfImproverService svc,
            CancellationToken ct) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(request.Output))
                    return Results.BadRequest(new { Error = "Output is required." });
                if (string.IsNullOrWhiteSpace(request.Criteria))
                    return Results.BadRequest(new { Error = "Criteria is required." });

                var result = await svc.EvaluateAsync(request, ct);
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
        .WithName("Evaluate")
        .WithDescription("Score output against criteria on a 0-100 scale with explanation");

        // ── POST /learn ───────────────────────────────────────────────
        group.MapPost("/learn", async Task<IResult> (
            LearnRequest request,
            SelfImproverService svc,
            CancellationToken ct) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(request.Input))
                    return Results.BadRequest(new { Error = "Input is required." });
                if (string.IsNullOrWhiteSpace(request.Output))
                    return Results.BadRequest(new { Error = "Output is required." });

                var result = await svc.LearnAsync(request, ct);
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
        .WithName("Learn")
        .WithDescription("Store a lesson from success (extracts skill) or failure (generates reflection)");

        // ── POST /recall ──────────────────────────────────────────────
        group.MapPost("/recall", async Task<IResult> (
            RecallRequest request,
            SelfImproverService svc,
            CancellationToken ct) =>
        {
            try
            {
                var result = await svc.RecallAsync(request, ct);
                return Results.Ok(result);
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message);
            }
        })
        .WithName("Recall")
        .WithDescription("Retrieve relevant context (reflections, skills, active prompt) for a task");

        // ── POST /research ────────────────────────────────────────────
        group.MapPost("/research", async Task<IResult> (
            ResearchRequest request,
            SelfImproverService svc,
            CancellationToken ct) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(request.Query))
                    return Results.BadRequest(new { Error = "Query is required." });

                var result = await svc.ResearchAsync(request, ct);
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
        .WithName("Research")
        .WithDescription("Research a topic using AI with caching for repeat queries");

        // ── POST /chat ────────────────────────────────────────────────
        group.MapPost("/chat", async Task<IResult> (
            ChatRequest request,
            SelfImproverService svc,
            HttpContext httpContext,
            CancellationToken ct) =>
        {
            try
            {
                if (request.Messages is not { Count: > 0 })
                    return Results.BadRequest(new { Error = "Messages are required." });

                // Handle streaming via SSE passthrough
                if (request.Stream)
                {
                    var streamResponse = await svc.ChatStreamAsync(request, ct);
                    httpContext.Response.ContentType = "text/event-stream";
                    httpContext.Response.Headers.CacheControl = "no-cache";
                    httpContext.Response.Headers.Connection = "keep-alive";

                    await using var stream = await streamResponse.Content.ReadAsStreamAsync(ct);
                    await stream.CopyToAsync(httpContext.Response.Body, ct);
                    return Results.Empty;
                }

                var result = await svc.ChatAsync(request, ct);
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
        .WithName("Chat")
        .WithDescription("Chat completion via ZeroRouter with optional SSE streaming");

        // ── GET /skills ───────────────────────────────────────────────
        group.MapGet("/skills", async Task<IResult> (
            string? appName,
            string? taskType,
            int? limit,
            SelfImproverService svc,
            CancellationToken ct) =>
        {
            try
            {
                var results = await svc.GetSkillsAsync(appName, taskType, limit ?? 50, ct);
                return Results.Ok(results);
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message);
            }
        })
        .WithName("ListSkills")
        .WithDescription("List learned skills with optional appName and taskType filters");

        // ── POST /skills ──────────────────────────────────────────────
        group.MapPost("/skills", async Task<IResult> (
            CreateSkillRequest request,
            SelfImproverService svc,
            CancellationToken ct) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(request.SkillName))
                    return Results.BadRequest(new { Error = "SkillName is required." });
                if (string.IsNullOrWhiteSpace(request.PromptTemplate))
                    return Results.BadRequest(new { Error = "PromptTemplate is required." });

                var id = await svc.SaveSkillAsync(request, ct);
                return Results.Created($"/api/self-improver/skills", new { Id = id });
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message);
            }
        })
        .WithName("CreateSkill")
        .WithDescription("Create a reusable skill with prompt template and examples");

        // ── DELETE /skills/{id} ───────────────────────────────────────
        group.MapDelete("/skills/{id:int}", async Task<IResult> (
            int id,
            SelfImproverService svc,
            CancellationToken ct) =>
        {
            try
            {
                var deleted = await svc.DeleteSkillAsync(id, ct);
                return deleted ? Results.NoContent() : Results.NotFound();
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message);
            }
        })
        .WithName("DeleteSkill")
        .WithDescription("Delete a skill by ID");

        // ── GET /prompts ──────────────────────────────────────────────
        group.MapGet("/prompts", async Task<IResult> (
            string? appName,
            string? taskType,
            int? limit,
            SelfImproverService svc,
            CancellationToken ct) =>
        {
            try
            {
                var results = await svc.GetPromptVersionsAsync(appName, taskType, limit ?? 50, ct);
                return Results.Ok(results);
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message);
            }
        })
        .WithName("ListPromptVersions")
        .WithDescription("List prompt versions with optional appName and taskType filters");

        // ── POST /prompts/evolve ──────────────────────────────────────
        group.MapPost("/prompts/evolve", async Task<IResult> (
            EvolvePromptRequest request,
            SelfImproverService svc,
            CancellationToken ct) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(request.CurrentPrompt))
                    return Results.BadRequest(new { Error = "CurrentPrompt is required." });
                if (request.TestCases is not { Count: > 0 })
                    return Results.BadRequest(new { Error = "At least one TestCase is required." });

                var result = await svc.EvolvePromptAsync(request, ct);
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
        .WithName("EvolvePrompt")
        .WithDescription("OPRO-style prompt evolution: generate variants, evaluate against test cases, keep the best");

        // ── GET /plans ────────────────────────────────────────────────
        group.MapGet("/plans", async Task<IResult> (
            string? status,
            string? priority,
            int? limit,
            SelfImproverService svc,
            CancellationToken ct) =>
        {
            try
            {
                var results = await svc.GetPlansAsync(status, priority, limit ?? 50, ct);
                return Results.Ok(results);
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message);
            }
        })
        .WithName("ListPlans")
        .WithDescription("List improvement plans with optional status and priority filters");

        // ── POST /plans ───────────────────────────────────────────────
        group.MapPost("/plans", async Task<IResult> (
            CreatePlanRequest request,
            SelfImproverService svc,
            CancellationToken ct) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(request.Title))
                    return Results.BadRequest(new { Error = "Title is required." });

                var id = await svc.CreatePlanAsync(request, ct);
                return Results.Created($"/api/self-improver/plans/{id}", new { Id = id });
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message);
            }
        })
        .WithName("CreatePlan")
        .WithDescription("Create an improvement plan with category, priority, and suggested actions");

        // ── PUT /plans/{id} ───────────────────────────────────────────
        group.MapPut("/plans/{id:int}", async Task<IResult> (
            int id,
            UpdatePlanRequest request,
            SelfImproverService svc,
            CancellationToken ct) =>
        {
            try
            {
                if (request.Status is null && request.Priority is null && request.Description is null)
                    return Results.BadRequest(new { Error = "At least one field (status, priority, description) must be provided." });

                await svc.UpdatePlanAsync(id, request, ct);
                return Results.NoContent();
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message);
            }
        })
        .WithName("UpdatePlan")
        .WithDescription("Update an improvement plan's status, priority, or description");

        // ── DELETE /plans/{id} ────────────────────────────────────────
        group.MapDelete("/plans/{id:int}", async Task<IResult> (
            int id,
            SelfImproverService svc,
            CancellationToken ct) =>
        {
            try
            {
                var deleted = await svc.DeletePlanAsync(id, ct);
                return deleted ? Results.NoContent() : Results.NotFound();
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message);
            }
        })
        .WithName("DeletePlan")
        .WithDescription("Delete an improvement plan by ID");

        // ── GET /logs ─────────────────────────────────────────────────
        group.MapGet("/logs", async Task<IResult> (
            string? operation,
            string? appName,
            int? limit,
            int? offset,
            SelfImproverService svc,
            CancellationToken ct) =>
        {
            try
            {
                var results = await svc.GetLogsAsync(operation, appName, limit ?? 100, offset ?? 0, ct);
                return Results.Ok(results);
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message);
            }
        })
        .WithName("QueryLogs")
        .WithDescription("Query process logs with optional operation, appName, limit, and offset filters");

        // ── GET /memory ───────────────────────────────────────────────
        group.MapGet("/memory", async Task<IResult> (
            string? category,
            string? key,
            int? limit,
            SelfImproverService svc,
            CancellationToken ct) =>
        {
            try
            {
                var results = await svc.GetMemoryAsync(category, key, limit ?? 100, ct);
                return Results.Ok(results);
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message);
            }
        })
        .WithName("QueryMemory")
        .WithDescription("Query memory entries with optional category and key filters");

        // ── POST /memory ──────────────────────────────────────────────
        group.MapPost("/memory", async Task<IResult> (
            CreateMemoryRequest request,
            SelfImproverService svc,
            CancellationToken ct) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(request.Category))
                    return Results.BadRequest(new { Error = "Category is required." });
                if (string.IsNullOrWhiteSpace(request.Key))
                    return Results.BadRequest(new { Error = "Key is required." });
                if (string.IsNullOrWhiteSpace(request.Value))
                    return Results.BadRequest(new { Error = "Value is required." });

                await svc.SaveMemoryAsync(request, ct);
                return Results.Created($"/api/self-improver/memory", new { Category = request.Category, Key = request.Key });
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message);
            }
        })
        .WithName("StoreMemory")
        .WithDescription("Store a memory entry with category, key, value, and confidence");

        // ── DELETE /memory/{id} ───────────────────────────────────────
        group.MapDelete("/memory/{id:int}", async Task<IResult> (
            int id,
            SelfImproverService svc,
            CancellationToken ct) =>
        {
            try
            {
                var deleted = await svc.DeleteMemoryAsync(id, ct);
                return deleted ? Results.NoContent() : Results.NotFound();
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message);
            }
        })
        .WithName("DeleteMemory")
        .WithDescription("Delete a memory entry by ID");

        // ── GET /settings ─────────────────────────────────────────────
        group.MapGet("/settings", async Task<IResult> (
            SelfImproverService svc,
            CancellationToken ct) =>
        {
            try
            {
                var settings = await svc.GetSettingsAsync(ct);
                return Results.Ok(settings);
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message);
            }
        })
        .WithName("GetSettings")
        .WithDescription("Get all plugin settings as JSON key-value pairs");

        // ── PUT /settings ─────────────────────────────────────────────
        group.MapPut("/settings", async Task<IResult> (
            Dictionary<string, string> settings,
            SelfImproverService svc,
            CancellationToken ct) =>
        {
            try
            {
                if (settings is not { Count: > 0 })
                    return Results.BadRequest(new { Error = "At least one setting is required." });

                await svc.SaveSettingsAsync(settings, ct);
                return Results.NoContent();
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message);
            }
        })
        .WithName("UpdateSettings")
        .WithDescription("Update plugin settings from a key-value dictionary");

        // ── POST /auto-improve ────────────────────────────────────────
        group.MapPost("/auto-improve", async Task<IResult> (
            AutoImproveRequest request,
            SelfImproverService svc,
            CancellationToken ct) =>
        {
            try
            {
                var result = await svc.AutoImproveAsync(request, ct);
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
        .WithName("AutoImprove")
        .WithDescription("Run autonomous self-improvement: analyze logs, reflect, plan, execute, verify, loop");

        // ── GET /status ───────────────────────────────────────────────
        group.MapGet("/status", async (
            SelfImproverService svc,
            IOptions<SelfImproverConfig> config,
            CancellationToken ct) =>
        {
            var isAvailable = await svc.IsZeroRouterAvailableAsync(ct);
            var stats = await svc.GetStatsAsync(ct);
            var cfg = config.Value;
            return Results.Ok(new
            {
                ZeroRouterAvailable = isAvailable,
                ZeroRouterUrl = cfg.ZeroRouterUrl,
                DefaultModel = cfg.DefaultModel,
                MaxRefineIterations = cfg.MaxRefineIterations,
                ScoreThreshold = cfg.ScoreThreshold,
                Temperature = cfg.Temperature,
                MaxTokens = cfg.MaxTokens,
                EnableResearch = cfg.EnableResearch,
                EnableMemory = cfg.EnableMemory,
                Stats = stats
            });
        })
        .WithName("GetSelfImproverStatus")
        .WithDescription("Health check with ZeroRouter connectivity, config, and aggregate statistics");
    }

    /// <inheritdoc />
    public override IReadOnlyList<PluginInstruction> GetInstructions() =>
        SelfImproverInstructions.GetAll();
}
