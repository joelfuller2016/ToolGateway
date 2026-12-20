using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent;

/// <summary>
/// Exposes tools from configured MCP servers through the gateway as OpenAI-compatible function
/// definitions, and lets authorized clients invoke them.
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
        Description: "Aggregates MCP server tools and exposes them as OpenAI-compatible functions",
        Version: "1.0.0",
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

        return base.InitializeAsync(config, ct);
    }

    /// <inheritdoc />
    /// <remarks>Services are registered in Program.cs before Build(); see <c>ToolRegistry</c>.</remarks>
    public override void RegisterServices(IServiceCollection services)
    {
        // No-op: ToolRegistry is registered in Program.cs before the service provider is built.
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

            var catalog = await registry.GetCatalogAsync(refresh == true, ct);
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
                var result = await registry.InvokeAsync(name, request?.Arguments ?? default, ct);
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

            var catalog = await registry.GetCatalogAsync(false, ct);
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
        new("Tool API",
            """
            - `GET /v1/tools` — OpenAI function definitions (`?refresh=true` bypasses the cache)
            - `POST /v1/tools/{name}/invoke` with `{"arguments": {...}}`

            Both require an API key or OAuth token with the `tools.invoke` scope.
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
