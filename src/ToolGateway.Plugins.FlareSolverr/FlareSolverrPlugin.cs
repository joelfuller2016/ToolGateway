using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.FlareSolverr.Instructions;
using ToolGateway.Plugins.FlareSolverr.Models;

namespace ToolGateway.Plugins.FlareSolverr;

/// <summary>
/// Gateway plugin that integrates FlareSolverr - Cloudflare bypass proxy for web scraping.
/// </summary>
public sealed class FlareSolverrPlugin : PluginBase<FlareSolverrConfig>
{
    public FlareSolverrPlugin(ILogger<FlareSolverrPlugin> logger) : base(logger)
    {
    }

    /// <inheritdoc />
    public override PluginMetadata Metadata { get; } = new(
        Name: "flaresolverr",
        DisplayName: "FlareSolverr",
        Description: "Cloudflare bypass proxy for web scraping protected sites",
        Version: "1.0.0",
        RepositoryUrl: "https://github.com/FlareSolverr/FlareSolverr",
        Author: "FlareSolverr Community",
        Tags: ["proxy", "cloudflare", "web-scraping", "anti-bot", "captcha"]);

    /// <inheritdoc />
    public override void RegisterServices(IServiceCollection services)
    {
        // No-op: FlareSolverrService, FlareSolverrDaemon, and HostedService are registered
        // in Program.cs before Build(). See the "FlareSolverr plugin services" section.
    }

    /// <inheritdoc />
    public override void RegisterRoutes(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/flaresolverr")
            .WithTags("FlareSolverr");

        group.MapGet("/status", async (FlareSolverrService svc, FlareSolverrDaemon daemon, CancellationToken ct) =>
        {
            var (isRunning, version, error) = await svc.GetStatusAsync(ct);
            return Results.Ok(new
            {
                IsRunning = isRunning,
                Version = version,
                Error = error,
                DaemonManaged = daemon.IsRunning,
                BinaryPath = daemon.BinaryPath,
                StartError = daemon.StartError
            });
        })
        .WithName("GetFlareSolverrStatus")
        .WithDescription("Returns FlareSolverr service status and version");

        group.MapPost("/solve", async Task<IResult> (SolveRequest request, FlareSolverrService svc, CancellationToken ct) =>
        {
            try
            {
                var result = await svc.SolveAsync(request, ct);
                return result.Status == "ok"
                    ? Results.Ok(result)
                    : Results.UnprocessableEntity(result);
            }
            catch (HttpRequestException)
            {
                return Results.StatusCode(503);
            }
        })
        .WithName("SolveUrl")
        .WithDescription("Bypasses Cloudflare protection for the given URL and returns the page content");

        group.MapGet("/sessions", async (FlareSolverrService svc, CancellationToken ct) =>
        {
            var result = await svc.ListSessionsAsync(ct);
            return Results.Ok(result);
        })
        .WithName("ListFlareSolverrSessions")
        .WithDescription("Lists all active browser sessions");

        group.MapPost("/sessions", async (string? sessionId, FlareSolverrService svc, CancellationToken ct) =>
        {
            var result = await svc.CreateSessionAsync(sessionId, ct);
            return Results.Ok(result);
        })
        .WithName("CreateFlareSolverrSession")
        .WithDescription("Creates a persistent browser session for reuse across solve requests");

        group.MapDelete("/sessions/{sessionId}", async (string sessionId, FlareSolverrService svc, CancellationToken ct) =>
        {
            var result = await svc.DestroySessionAsync(sessionId, ct);
            return Results.Ok(result);
        })
        .WithName("DestroyFlareSolverrSession")
        .WithDescription("Destroys a persistent browser session");

        group.MapPost("/restart", async (FlareSolverrDaemon daemon, CancellationToken ct) =>
        {
            await daemon.RestartAsync(ct);
            return Results.Ok(new { Restarted = true });
        })
        .WithName("RestartFlareSolverr")
        .WithDescription("Restarts the managed FlareSolverr process");
    }

    /// <inheritdoc />
    public override IReadOnlyList<PluginInstruction> GetInstructions() =>
        FlareSolverrInstructions.GetAll();
}
