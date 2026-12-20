using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Agent;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent;

/// <summary>
/// Exposes tools from configured MCP servers through the gateway as OpenAI-compatible function
/// definitions, and serves an OpenAI-compatible chat-completions agent that executes those tools.
/// </summary>
public sealed class ToolAgentPlugin : PluginBase<ToolAgentConfig>
{
    /// <summary>Plugin name used for registration, health checks, and tests.</summary>
    public const string PluginName = "tool-agent";

    /// <summary>Creates the plugin.</summary>
    public ToolAgentPlugin(ILogger<ToolAgentPlugin> logger) : base(logger)
    {
    }

    /// <inheritdoc />
    public override PluginMetadata Metadata { get; } = new(
        Name: PluginName,
        DisplayName: "Tool Agent",
        Description: "Aggregates MCP server tools and serves them to models through an OpenAI-compatible agent",
        Version: "1.1.0",
        RepositoryUrl: null,
        Author: null,
        Tags: ["ai", "mcp", "tools", "agent", "openai-compatible"]);

    /// <inheritdoc />
    public override Task InitializeAsync(ToolAgentConfig config, CancellationToken ct)
    {
        var errors = ToolAgentConfigValidator.Validate(config);
        if (errors.Count > 0)
        {
            Status = PluginStatus.Error;
            Logger.LogError("Tool Agent configuration is invalid: {Errors}", string.Join("; ", errors));
            return Task.CompletedTask;
        }

        // A disabled agent's settings are never read, so their problems leave the tools API running.
        if (config.DisabledAgentProblems.Count > 0)
        {
            Logger.LogWarning(
                "Tool Agent: the disabled agent has invalid settings, which are ignored while it is off and will fail the plugin once it is on: {Problems}",
                string.Join("; ", config.DisabledAgentProblems));
        }

        return base.InitializeAsync(config, ct);
    }

    /// <inheritdoc />
    /// <remarks>Services are registered in Program.cs before Build(); see <c>ToolRegistry</c> and <c>AgentLoop</c>.</remarks>
    public override void RegisterServices(IServiceCollection services)
    {
        // No-op: services are registered in Program.cs before the service provider is built.
    }

    /// <inheritdoc />
    public override void RegisterRoutes(IEndpointRouteBuilder routes)
    {
        var tools = routes.MapGroup("/v1/tools")
            .WithTags("ToolAgent")
            .RequireAuthorization(GatewayPolicyNames.Tools);

        tools.MapGet("/", async Task<IResult> (ToolRegistry registry, bool? refresh, CancellationToken ct) =>
        {
            if (Status != PluginStatus.Ready)
                return NotReady();

            var catalog = await registry.GetCatalogAsync(refresh == true, ct).ConfigureAwait(false);
            return Results.Ok(new
            {
                @object = "list",
                data = catalog.Tools.Select(t => new
                {
                    type = "function",
                    function = new { name = t.Name, description = t.Description, parameters = t.InputSchema },
                    source = t.Source
                }),
                sources = catalog.Sources,
                retrieved_at = catalog.RetrievedAt
            });
        })
        .WithName("ListTools")
        .WithDescription("Lists available tools as OpenAI function definitions. Requires the tools.invoke scope.");

        tools.MapPost("/{name}/invoke", async Task<IResult> (
            string name, ToolInvokeRequest? request, ToolRegistry registry, CancellationToken ct) =>
        {
            if (Status != PluginStatus.Ready)
                return NotReady();

            try
            {
                var result = await registry.InvokeAsync(name, request?.Arguments ?? default, ct).ConfigureAwait(false);
                return Results.Ok(new
                {
                    name = result.Name,
                    is_error = result.IsError,
                    content = result.Content,
                    truncated = result.Truncated,
                    duration_ms = (long)result.Duration.TotalMilliseconds
                });
            }
            catch (UnknownToolException ex)
            {
                return Results.NotFound(Error(ex.Message, "not_found_error"));
            }
            catch (ToolArgumentException ex)
            {
                return Results.BadRequest(Error(ex.Message, "invalid_request_error"));
            }
        })
        .WithName("InvokeTool")
        .WithDescription("Invokes a tool with JSON arguments. Requires the tools.invoke scope.");

        routes.MapGet("/api/tool-agent/status", async (ToolRegistry registry, CancellationToken ct) =>
        {
            // Never contact MCP servers (which may launch processes) unless the plugin is ready.
            if (Status != PluginStatus.Ready)
                return Results.Ok(new { Status = Status.ToString(), ToolCount = 0, Sources = Array.Empty<ToolSourceStatus>(), RetrievedAt = (DateTimeOffset?)null });

            var catalog = await registry.GetCatalogAsync(false, ct).ConfigureAwait(false);
            return Results.Ok(new
            {
                Status = Status.ToString(),
                ToolCount = catalog.Tools.Count,
                catalog.Sources,
                catalog.RetrievedAt
            });
        })
        .WithTags("ToolAgent")
        .WithName("GetToolAgentStatus")
        .WithDescription("Returns plugin status and per-server tool counts (internal).");

        AgentEndpoints.Map(routes, () => Status);
    }

    /// <inheritdoc />
    public override IReadOnlyList<PluginInstruction> GetInstructions() =>
    [
        new("Configure MCP servers",
            """
            Add servers under `Plugins:ToolAgent:McpServers` (prefer user secrets or environment variables
            for machine-specific paths and tokens):

            ```json
            { "Name": "time", "Transport": "Stdio", "Command": "mcp-server-time", "Arguments": ["--local-timezone=UTC"] }
            { "Name": "github", "Transport": "Http", "Url": "https://api.githubcopilot.com/mcp/",
              "Headers": { "Authorization": "Bearer <token>" } }
            ```

            Tools are exposed as `<server>__<tool>`. A tool name that has characters other than letters, digits,
            `_` and `-`, that would pass 64 characters, or that already ends in `_` and 8 lowercase hex digits,
            is sanitized and given a short hash of its original name (for example `weather__get_weather_1a2b3c4d`
            for `get.weather`), so a gateway name always calls the same tool.
            """,
            InstructionCategory.Configuration, 1),
        new("Configure the chat agent",
            """
            `Plugins:ToolAgent:Agent` maps client-facing model ids to upstream models and sets small-model limits:

            ```json
            "Agent": {
              "InferenceBaseUrl": "http://localhost:5256/v1",
              "Models": [ { "Id": "local-agent", "InferenceModel": "ollama/gpt-oss:20b" } ],
              "DefaultModelId": "local-agent",
              "EmbeddingBaseUrl": "http://localhost:11434",
              "EmbeddingModel": "embeddinggemma",
              "MaxToolsPerRequest": 8,
              "MaxToolRounds": 5
            }
            ```

            Each request is offered only the most relevant tools (embedding similarity, falling back to keywords).
            Invalid tool calls get corrective error messages; after `MaxInvalidToolCalls` tools are withheld, and
            after `MaxToolRounds` a final answer is forced.
            """,
            InstructionCategory.Configuration, 2),
        new("Tool and agent API",
            """
            - `GET /v1/tools`: OpenAI function definitions (`?refresh=true` bypasses the cache). Scope `tools.invoke`.
            - `POST /v1/tools/{name}/invoke` with `{"arguments": {...}}`. Scope `tools.invoke`.
            - `POST /v1/chat/completions`: OpenAI-compatible. A request with a non-empty `tools` or `functions` array,
              `tool_choice: "none"` or `function_call: "none"` is passed through: it is forwarded upstream with only
              `model` mapped to the configured `InferenceModel` and the gateway-only `tool_trace` field removed. Every
              other request runs the gateway's tool loop. `tools` and `functions` must be arrays when present (any other
              value is a 400). An omitted `model` uses `DefaultModelId`; a supplied `model` must be a non-empty string.
              Supports `stream: true`. The tool loop returns one choice, so
              `n` must be 1 or omitted unless the request is passed through. Add `"tool_trace": true` to include
              executed calls in the response. Scope `chat`.
            - `GET /v1/models`: models served by the agent. Scope `chat`.
            """,
            InstructionCategory.Api, 1)
    ];

    private static object Error(string message, string type) => new { error = new { message, type } };

    private IResult NotReady() =>
        Results.Json(Error($"Tool Agent plugin is {Status}.", "service_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
}

/// <summary>Request body for <c>POST /v1/tools/{name}/invoke</c>.</summary>
/// <param name="Arguments">JSON object of tool arguments.</param>
public sealed record ToolInvokeRequest(JsonElement? Arguments);
