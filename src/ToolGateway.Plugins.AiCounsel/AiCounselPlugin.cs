using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.AiCounsel.Instructions;
using ToolGateway.Plugins.AiCounsel.Models;

namespace ToolGateway.Plugins.AiCounsel;

/// <summary>
/// Gateway plugin that exposes ai-counsel multi-model deliberation as REST endpoints.
/// All models route through ZeroRouter for free model access.
/// </summary>
public sealed class AiCounselPlugin : PluginBase<AiCounselConfig>
{
    public AiCounselPlugin(ILogger<AiCounselPlugin> logger) : base(logger)
    {
    }

    /// <inheritdoc />
    public override PluginMetadata Metadata { get; } = new(
        Name: "ai-counsel",
        DisplayName: "AI Counsel",
        Description: "Multi-model deliberation where AI models debate and refine positions via ZeroRouter",
        Version: "1.0.0",
        RepositoryUrl: "https://github.com/joelfuller2016/source-ai-counsel.git",
        Author: "Joel Fuller",
        Tags: ["ai", "deliberation", "consensus", "multi-model", "zerorouter"]);

    /// <inheritdoc />
    public override void RegisterServices(IServiceCollection services)
    {
        // No-op: AiCounselService registered in Program.cs before Build().
    }

    /// <inheritdoc />
    public override void RegisterRoutes(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/ai-counsel")
            .WithTags("AiCounsel");

        group.MapPost("/deliberate", async Task<IResult> (
            DeliberateRequest request,
            AiCounselService svc,
            IOptions<AiCounselConfig> config,
            CancellationToken ct) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(request.Question))
                    return Results.BadRequest(new { Error = "Question is required." });

                var cfg = config.Value;
                var participants = request.Participants?
                    .Select(p => (p.Adapter, p.Model))
                    .ToList();

                var result = await svc.DeliberateAsync(
                    question: request.Question,
                    mode: request.Mode ?? "quick",
                    rounds: request.Rounds ?? cfg.DefaultRounds,
                    workingDirectory: request.WorkingDirectory,
                    participants: participants,
                    ct: ct);

                return Results.Content(result, "application/json");
            }
            catch (TimeoutException ex)
            {
                return Results.Json(new { Error = ex.Message, ErrorType = "timeout" }, statusCode: 504);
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
        .WithName("Deliberate")
        .WithDescription("Run a multi-model deliberation — AI models debate and converge on a recommendation");

        group.MapGet("/status", async (AiCounselService svc, IOptions<AiCounselConfig> config, CancellationToken ct) =>
        {
            var cfg = config.Value;
            var zeroRouterUp = await svc.IsZeroRouterAvailableAsync(ct);
            var installed = svc.IsInstalled();

            return Results.Ok(new
            {
                Installed = installed,
                LocalPath = cfg.LocalPath,
                ZeroRouterAvailable = zeroRouterUp,
                ZeroRouterUrl = cfg.ZeroRouterUrl,
                DefaultModel = cfg.DefaultModel,
                DefaultRounds = cfg.DefaultRounds,
                TimeoutSeconds = cfg.TimeoutSeconds
            });
        })
        .WithName("GetAiCounselStatus")
        .WithDescription("Returns ai-counsel installation status and ZeroRouter connectivity");

        group.MapGet("/models", async (AiCounselService svc, CancellationToken ct) =>
        {
            var available = await svc.IsZeroRouterAvailableAsync(ct);
            if (!available)
                return Results.StatusCode(503);

            // Return the configured ZeroRouter models for deliberation
            return Results.Ok(new
            {
                Adapter = "zerorouter",
                Models = new[]
                {
                    new { Id = "auto", Label = "ZeroRouter Auto (Best Available)", Tier = "auto" },
                    new { Id = "deepseek-ai/DeepSeek-V3.2", Label = "DeepSeek V3.2", Tier = "flagship" },
                    new { Id = "deepseek-ai/DeepSeek-R1", Label = "DeepSeek R1", Tier = "reasoning" },
                    new { Id = "Qwen/Qwen3-235B-A22B", Label = "Qwen3 235B", Tier = "flagship" },
                    new { Id = "meta-llama/Llama-3.3-70B-Instruct", Label = "Llama 3.3 70B", Tier = "general" },
                    new { Id = "mistralai/mistral-large-3-675b-instruct-2512", Label = "Mistral Large 675B", Tier = "flagship" },
                    new { Id = "nvidia/llama-3.3-nemotron-super-49b-v1", Label = "Nemotron Super 49B", Tier = "balanced" },
                    new { Id = "Qwen/Qwen3-Coder-480B-A35B-Instruct", Label = "Qwen3 Coder 480B", Tier = "coding" },
                }
            });
        })
        .WithName("GetAiCounselModels")
        .WithDescription("Returns available deliberation models from ZeroRouter");
    }

    /// <inheritdoc />
    public override IReadOnlyList<PluginInstruction> GetInstructions() =>
        AiCounselInstructions.GetAll();
}
