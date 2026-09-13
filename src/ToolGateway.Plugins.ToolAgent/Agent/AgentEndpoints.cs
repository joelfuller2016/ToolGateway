using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.ToolAgent.Agent;

/// <summary>
/// Maps the OpenAI-compatible agent surface: <c>POST /v1/chat/completions</c> and <c>GET /v1/models</c>,
/// both requiring the <c>chat</c> scope.
/// </summary>
internal static class AgentEndpoints
{
    /// <summary>Interval between SSE keep-alive comments while a streamed agent run is working.</summary>
    internal static TimeSpan KeepAliveInterval { get; set; } = TimeSpan.FromSeconds(10);

    public static void Map(IEndpointRouteBuilder routes, Func<PluginStatus> pluginStatus)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(pluginStatus);

        var v1 = routes.MapGroup("/v1")
            .WithTags("ToolAgent")
            .RequireAuthorization(GatewayPolicyNames.Chat);

        // Handler services are marked [FromServices] explicitly so hosts that map these routes without registering
        // the agent services fail only when an agent endpoint is called, never while building the endpoint table.
        v1.MapGet("/models", ([Microsoft.AspNetCore.Mvc.FromServices] IOptions<ToolAgentConfig> config) =>
        {
            var models = config.Value.Agent.Models.Select(m => (JsonNode?)new JsonObject
            {
                ["id"] = m.Id,
                ["object"] = "model",
                ["created"] = 0,
                ["owned_by"] = "toolgateway",
                ["description"] = m.Description
            }).ToArray();

            return Results.Text(new JsonObject { ["object"] = "list", ["data"] = new JsonArray(models) }.ToJsonString(), "application/json");
        })
        .WithName("ListAgentModels")
        .WithDescription("Lists models served by the tool agent. Requires the chat scope.");

        v1.MapPost("/chat/completions", (
                HttpContext http,
                [Microsoft.AspNetCore.Mvc.FromServices] AgentLoop loop,
                [Microsoft.AspNetCore.Mvc.FromServices] IChatInference inference,
                [Microsoft.AspNetCore.Mvc.FromServices] IOptions<ToolAgentConfig> config,
                [Microsoft.AspNetCore.Mvc.FromServices] ILoggerFactory loggerFactory) =>
                HandleChatAsync(http, loop, inference, config.Value, loggerFactory.CreateLogger(typeof(AgentEndpoints).FullName!), pluginStatus))
            .WithName("AgentChatCompletions")
            .WithDescription("OpenAI-compatible chat completions with server-side tool execution. Requires the chat scope.");
    }

    internal static async Task HandleChatAsync(
        HttpContext http, AgentLoop loop, IChatInference inference, ToolAgentConfig config, ILogger logger, Func<PluginStatus> pluginStatus)
    {
        var ct = http.RequestAborted;

        if (pluginStatus() != PluginStatus.Ready || !config.Agent.Enabled)
        {
            await WriteErrorAsync(http, StatusCodes.Status503ServiceUnavailable, "The tool agent is not available.", "service_unavailable");
            return;
        }

        JsonObject? request;
        try
        {
            request = await JsonNode.ParseAsync(http.Request.Body, cancellationToken: ct) as JsonObject;
        }
        catch (JsonException ex)
        {
            await WriteErrorAsync(http, StatusCodes.Status400BadRequest, $"Request body is not valid JSON: {ex.Message}", "invalid_request_error");
            return;
        }

        if (request is null)
        {
            await WriteErrorAsync(http, StatusCodes.Status400BadRequest, "Request body must be a JSON object.", "invalid_request_error");
            return;
        }

        var preparation = loop.Prepare(request);
        if (!preparation.IsValid)
        {
            var status = preparation.ErrorType == "model_not_found" ? StatusCodes.Status404NotFound : StatusCodes.Status400BadRequest;
            await WriteErrorAsync(http, status, preparation.Error!, preparation.ErrorType!);
            return;
        }

        if (preparation.Mode == AgentMode.Passthrough)
        {
            await ProxyAsync(http, inference, loop.BuildPassthroughBody(request, preparation), logger);
            return;
        }

        if (preparation.Stream)
        {
            await StreamAgentAsync(http, loop, request, preparation, logger);
            return;
        }

        try
        {
            var result = await loop.RunAsync(request, preparation, ct);
            http.Response.StatusCode = StatusCodes.Status200OK;
            http.Response.ContentType = "application/json";
            await http.Response.WriteAsync(result.Response.ToJsonString(), ct);
        }
        catch (InferenceException ex)
        {
            logger.LogWarning(ex, "Agent inference failed");
            await WriteErrorAsync(http, StatusCodes.Status502BadGateway, ex.Message, "upstream_error");
        }
    }

    private static async Task ProxyAsync(HttpContext http, IChatInference inference, JsonObject body, ILogger logger)
    {
        var ct = http.RequestAborted;
        HttpResponseMessage upstream;
        try
        {
            upstream = await inference.SendAsync(body, ct);
        }
        catch (InferenceException ex)
        {
            logger.LogWarning(ex, "Passthrough inference failed");
            await WriteErrorAsync(http, StatusCodes.Status502BadGateway, ex.Message, "upstream_error");
            return;
        }

        using (upstream)
        {
            http.Response.StatusCode = (int)upstream.StatusCode;
            var contentType = upstream.Content.Headers.ContentType?.ToString();
            if (contentType is not null)
                http.Response.ContentType = contentType;
            if (contentType?.StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase) == true)
            {
                http.Response.Headers.CacheControl = "no-cache";
                http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
            }

            await using var stream = await upstream.Content.ReadAsStreamAsync(ct);
            await stream.CopyToAsync(http.Response.Body, ct);
        }
    }

    private static async Task StreamAgentAsync(HttpContext http, AgentLoop loop, JsonObject request, AgentPreparation preparation, ILogger logger)
    {
        var ct = http.RequestAborted;
        http.Response.StatusCode = StatusCodes.Status200OK;
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        http.Response.Headers["X-Accel-Buffering"] = "no";
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        await http.Response.Body.FlushAsync(ct);

        var run = loop.RunAsync(request, preparation, ct);
        while (!run.IsCompleted)
        {
            var finished = await Task.WhenAny(run, Task.Delay(KeepAliveInterval, ct));
            if (finished != run)
                await WriteRawAsync(http, ": keep-alive\n\n", ct);
        }

        AgentResult result;
        try
        {
            result = await run;
        }
        catch (InferenceException ex)
        {
            logger.LogWarning(ex, "Streamed agent inference failed");
            await WriteDataAsync(http, new JsonObject { ["error"] = new JsonObject { ["message"] = ex.Message, ["type"] = "upstream_error" } }, ct);
            await WriteRawAsync(http, "data: [DONE]\n\n", ct);
            return;
        }

        var response = result.Response;
        var finishReason = AgentLoop.GetString(((response["choices"] as JsonArray)?[0] as JsonObject)?["finish_reason"]) ?? "stop";

        await WriteDataAsync(http, Chunk(response, new JsonObject { ["role"] = "assistant", ["content"] = result.Content }, null), ct);

        var last = Chunk(response, new JsonObject(), finishReason);
        if (response["usage"] is { } usage)
            last["usage"] = usage.DeepClone();
        if (response["tool_trace"] is { } trace)
            last["tool_trace"] = trace.DeepClone();
        await WriteDataAsync(http, last, ct);
        await WriteRawAsync(http, "data: [DONE]\n\n", ct);
    }

    private static JsonObject Chunk(JsonObject response, JsonObject delta, string? finishReason) => new()
    {
        ["id"] = response["id"]?.DeepClone(),
        ["object"] = "chat.completion.chunk",
        ["created"] = response["created"]?.DeepClone(),
        ["model"] = response["model"]?.DeepClone(),
        ["choices"] = new JsonArray(new JsonObject
        {
            ["index"] = 0,
            ["delta"] = delta,
            ["finish_reason"] = finishReason
        })
    };

    private static async Task WriteDataAsync(HttpContext http, JsonObject payload, CancellationToken ct) =>
        await WriteRawAsync(http, $"data: {payload.ToJsonString()}\n\n", ct);

    private static async Task WriteRawAsync(HttpContext http, string text, CancellationToken ct)
    {
        await http.Response.WriteAsync(text, ct);
        await http.Response.Body.FlushAsync(ct);
    }

    private static async Task WriteErrorAsync(HttpContext http, int status, string message, string type)
    {
        if (http.Response.HasStarted)
            return;

        http.Response.StatusCode = status;
        http.Response.ContentType = "application/json";
        await http.Response.WriteAsync(
            new JsonObject { ["error"] = new JsonObject { ["message"] = message, ["type"] = type } }.ToJsonString(),
            http.RequestAborted);
    }
}
