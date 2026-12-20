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
    private const string UnavailableMessage = "The tool agent is not available.";

    // Duplicate properties fail the parse, so they get the invalid-JSON 400. Otherwise JsonObject accepts them and
    // throws ArgumentException when the object is first read, which turned such a request into a 500.
    private static readonly JsonDocumentOptions RequestJsonOptions = new() { AllowDuplicateProperties = false };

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
            // Advertise models only when chat completions can actually serve them.
            if (!IsAvailable(config.Value, pluginStatus))
                return Results.Text(ErrorJson(UnavailableMessage, "service_unavailable"), "application/json", statusCode: StatusCodes.Status503ServiceUnavailable);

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

        if (!IsAvailable(config, pluginStatus))
        {
            await WriteErrorAsync(http, StatusCodes.Status503ServiceUnavailable, UnavailableMessage, "service_unavailable").ConfigureAwait(false);
            return;
        }

        JsonObject? request;
        try
        {
            request = await JsonNode.ParseAsync(http.Request.Body, documentOptions: RequestJsonOptions, cancellationToken: ct).ConfigureAwait(false) as JsonObject;
        }
        catch (JsonException ex)
        {
            await WriteErrorAsync(http, StatusCodes.Status400BadRequest, $"Request body is not valid JSON: {ex.Message}", "invalid_request_error").ConfigureAwait(false);
            return;
        }

        if (request is null)
        {
            await WriteErrorAsync(http, StatusCodes.Status400BadRequest, "Request body must be a JSON object.", "invalid_request_error").ConfigureAwait(false);
            return;
        }

        var preparation = loop.Prepare(request);
        if (!preparation.IsValid)
        {
            var status = preparation.ErrorType == "model_not_found" ? StatusCodes.Status404NotFound : StatusCodes.Status400BadRequest;
            await WriteErrorAsync(http, status, preparation.Error!, preparation.ErrorType!).ConfigureAwait(false);
            return;
        }

        if (preparation.Mode == AgentMode.Passthrough)
        {
            await ProxyAsync(http, inference, loop.BuildPassthroughBody(request, preparation), logger).ConfigureAwait(false);
            return;
        }

        if (preparation.Stream)
        {
            await StreamAgentAsync(http, loop, request, preparation, config.Agent.StreamKeepAliveInterval, logger).ConfigureAwait(false);
            return;
        }

        try
        {
            var result = await loop.RunAsync(request, preparation, ct).ConfigureAwait(false);
            http.Response.StatusCode = StatusCodes.Status200OK;
            http.Response.ContentType = "application/json";
            await http.Response.WriteAsync(result.Response.ToJsonString(), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await WriteErrorAsync(http, StatusCodes.Status504GatewayTimeout, "Agent request deadline exceeded.", "request_timeout").ConfigureAwait(false);
        }
        catch (InferenceException ex)
        {
            logger.LogWarning(ex, "Agent inference failed");
            await WriteErrorAsync(http, StatusCodes.Status502BadGateway, ex.Message, "upstream_error").ConfigureAwait(false);
        }
    }

    private static bool IsAvailable(ToolAgentConfig config, Func<PluginStatus> pluginStatus) =>
        pluginStatus() == PluginStatus.Ready && config.Agent is { Enabled: true };

    private static async Task ProxyAsync(HttpContext http, IChatInference inference, JsonObject body, ILogger logger)
    {
        var ct = http.RequestAborted;
        HttpResponseMessage upstream;
        try
        {
            upstream = await inference.SendAsync(body, ct).ConfigureAwait(false);
        }
        catch (InferenceException ex)
        {
            logger.LogWarning(ex, "Passthrough inference failed");
            await WriteErrorAsync(http, StatusCodes.Status502BadGateway, ex.Message, "upstream_error").ConfigureAwait(false);
            return;
        }

        // HttpClient does not take ownership of the request, so it is released together with the response.
        using (upstream)
        using (upstream.RequestMessage)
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

            var stream = await upstream.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                await stream.CopyToAsync(http.Response.Body, ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task StreamAgentAsync(
        HttpContext http, AgentLoop loop, JsonObject request, AgentPreparation preparation, TimeSpan keepAliveInterval, ILogger logger)
    {
        var ct = http.RequestAborted;
        http.Response.StatusCode = StatusCodes.Status200OK;
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        http.Response.Headers["X-Accel-Buffering"] = "no";
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        await http.Response.Body.FlushAsync(ct).ConfigureAwait(false);

        var run = loop.RunAsync(request, preparation, ct);
        try
        {
            while (!run.IsCompleted)
            {
                var finished = await Task.WhenAny(run, Task.Delay(keepAliveInterval, ct)).ConfigureAwait(false);
                if (finished != run)
                    await WriteRawAsync(http, ": keep-alive\n\n", ct).ConfigureAwait(false);
            }
        }
        catch
        {
            // Cancellation or a failed keep-alive write (client gone) ends the request while the run may still be
            // finishing; observe its outcome so a fault is logged instead of becoming an unobserved task exception.
            _ = run.ContinueWith(
                static (task, state) => ((ILogger)state!).LogDebug(task.Exception, "Agent run faulted after the streamed request ended"),
                logger,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw;
        }

        AgentResult result;
        try
        {
            result = await run.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await WriteDataAsync(http, new JsonObject { ["error"] = new JsonObject { ["message"] = "Agent request deadline exceeded.", ["type"] = "request_timeout" } }, ct).ConfigureAwait(false);
            await WriteRawAsync(http, "data: [DONE]\n\n", ct).ConfigureAwait(false);
            return;
        }
        catch (InferenceException ex)
        {
            logger.LogWarning(ex, "Streamed agent inference failed");
            await WriteDataAsync(http, new JsonObject { ["error"] = new JsonObject { ["message"] = ex.Message, ["type"] = "upstream_error" } }, ct).ConfigureAwait(false);
            await WriteRawAsync(http, "data: [DONE]\n\n", ct).ConfigureAwait(false);
            return;
        }

        var response = result.Response;
        var finalChoice = (response["choices"] as JsonArray)?[0] as JsonObject;
        var finishReason = AgentLoop.GetString(finalChoice?["finish_reason"]) ?? "stop";
        var includeUsage = preparation.IncludeUsage;

        var answer = new JsonObject { ["role"] = "assistant", ["content"] = result.Content };
        // A refusal comes with null content; streamed as content alone it would read as an empty answer.
        if (AgentLoop.GetString(AgentLoop.FirstMessage(response)?["refusal"]) is { } refusal)
        {
            answer["refusal"] = refusal;
            if (result.Content.Length == 0)
                answer["content"] = null;
        }

        // Token log probabilities the client asked for (logprobs is forwarded to inference) travel with the answer, as
        // they do in a JSON response; the whole answer is one delta, so they all go on its chunk.
        await WriteDataAsync(http, Chunk(response, Choice(answer, null, finalChoice?["logprobs"]), includeUsage), ct).ConfigureAwait(false);

        var last = Chunk(response, Choice(new JsonObject(), finishReason), includeUsage);
        if (response["tool_trace"] is { } trace)
            last["tool_trace"] = trace.DeepClone();
        await WriteDataAsync(http, last, ct).ConfigureAwait(false);

        // As OpenAI streams with stream_options.include_usage: one more chunk, with an empty choices array, carries the
        // usage of the whole request (every inference call of the run). Without the option no chunk carries usage.
        if (includeUsage)
        {
            var usage = Chunk(response, new JsonArray(), includeUsage: false);
            usage["usage"] = response["usage"]?.DeepClone();
            await WriteDataAsync(http, usage, ct).ConfigureAwait(false);
        }

        await WriteRawAsync(http, "data: [DONE]\n\n", ct).ConfigureAwait(false);
    }

    // With include_usage, OpenAI sends "usage": null on every chunk except the final usage chunk.
    private static JsonObject Chunk(JsonObject response, JsonArray choices, bool includeUsage)
    {
        var chunk = new JsonObject
        {
            ["id"] = response["id"]?.DeepClone(),
            ["object"] = "chat.completion.chunk",
            ["created"] = response["created"]?.DeepClone(),
            ["model"] = response["model"]?.DeepClone(),
            ["choices"] = choices
        };
        if (includeUsage)
            chunk["usage"] = null;
        return chunk;
    }

    private static JsonArray Choice(JsonObject delta, string? finishReason, JsonNode? logprobs = null)
    {
        var choice = new JsonObject { ["index"] = 0, ["delta"] = delta };
        if (logprobs is not null)
            choice["logprobs"] = logprobs.DeepClone();
        choice["finish_reason"] = finishReason;
        return new JsonArray(choice);
    }

    private static Task WriteDataAsync(HttpContext http, JsonObject payload, CancellationToken ct) =>
        WriteRawAsync(http, $"data: {payload.ToJsonString()}\n\n", ct);

    private static async Task WriteRawAsync(HttpContext http, string text, CancellationToken ct)
    {
        await http.Response.WriteAsync(text, ct).ConfigureAwait(false);
        await http.Response.Body.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task WriteErrorAsync(HttpContext http, int status, string message, string type)
    {
        if (http.Response.HasStarted)
            return;

        http.Response.StatusCode = status;
        http.Response.ContentType = "application/json";
        await http.Response.WriteAsync(ErrorJson(message, type), http.RequestAborted).ConfigureAwait(false);
    }

    private static string ErrorJson(string message, string type) =>
        new JsonObject { ["error"] = new JsonObject { ["message"] = message, ["type"] = type } }.ToJsonString();
}
