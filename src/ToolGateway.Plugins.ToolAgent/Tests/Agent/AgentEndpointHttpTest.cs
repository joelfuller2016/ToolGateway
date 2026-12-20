using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Agent;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.Tests.Agent;

/// <summary>
/// Hosts the agent endpoints on an isolated Kestrel app and exercises them over real HTTP:
/// JSON responses, SSE streaming with keep-alives, raw passthrough, and OpenAI-style errors.
/// </summary>
public sealed class AgentEndpointHttpTest : IPluginTest<ToolAgentPlugin>
{
    public string TestName => "agent-endpoints-http";
    public string Description => "Serves /v1/chat/completions and /v1/models over HTTP: JSON, SSE with keep-alive, passthrough, and 400/404/502/503 errors";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => ToolAgentPlugin.PluginName;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        void Check(bool condition, string failure)
        {
            if (!condition) errors.Add(failure);
        }

        static string? S(JsonNode? node) => AgentLoop.GetString(node);

        var inference = new FakeChatInference();
        var source = new FakeToolSource("weather",
            [
                new SourceTool("get_weather", "Current weather for a city",
                    FakeToolSource.Schema("""{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}"""))
            ],
            call: (_, args, _) => Task.FromResult(new SourceToolResult(false, $"Sunny in {args["city"].GetString()}")));
        var config = new ToolAgentConfig
        {
            Agent = new AgentOptions
            {
                Models = [new AgentModelConfig { Id = "agent-small", InferenceModel = "ollama/gpt-oss:20b", Description = "Small agent" }],
                DefaultModelId = "agent-small",
                EmbeddingBaseUrl = null,
                StreamKeepAliveInterval = TimeSpan.FromMilliseconds(100) // per host; no process-wide state to restore
            }
        };
        var options = Options.Create(config);
        await using var registry = new ToolRegistry([source], config, NullLogger<ToolRegistry>.Instance, TimeProvider.System);
        var loop = new AgentLoop(inference, registry,
            new ToolSelector(new FakeEmbeddingClient(_ => [1f], configured: false), options, NullLogger<ToolSelector>.Instance),
            options, NullLogger<AgentLoop>.Instance);

        var ready = true;
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "AgentEndpointTest" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton<IChatInference>(inference);
        builder.Services.AddSingleton(loop);
        builder.Services.AddSingleton<IOptions<ToolAgentConfig>>(options);
        builder.Services.AddAuthorization(o => o.AddPolicy(GatewayPolicyNames.Chat, p => p.RequireAssertion(_ => true)));

        await using var app = builder.Build();
        app.UseAuthorization();
        AgentEndpoints.Map(app, () => ready ? PluginStatus.Ready : PluginStatus.Error);

        await app.StartAsync(ct);
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            using var client = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(20) };

            // 1. Non-streaming tool loop
            inference
                .Then(FakeChatInference.ToolCalls(("c1", "weather__get_weather", """{"city":"Oslo"}""")))
                .Then(FakeChatInference.Text("Sunny in Oslo today."));
            var (status1, body1, type1) = await PostAsync(client, """{"model":"agent-small","messages":[{"role":"user","content":"Weather in Oslo?"}]}""", ct);
            var json1 = JsonNode.Parse(body1);
            Check(status1 == 200 && type1?.StartsWith("application/json", StringComparison.Ordinal) == true, $"1: status {status1}, type {type1}");
            Check(S(json1?["choices"]?[0]?["message"]?["content"]) == "Sunny in Oslo today." && S(json1?["model"]) == "agent-small",
                $"1: body {body1}");

            // 2. Streamed agent run with keep-alive comments
            inference.Delay = TimeSpan.FromMilliseconds(400);
            inference.Then(FakeChatInference.Text("Streamed answer."));
            var (status2, body2, type2) = await PostAsync(client, """{"model":"agent-small","stream":true,"messages":[{"role":"user","content":"Say something"}]}""", ct);
            inference.Delay = TimeSpan.Zero;
            var dataLines = body2.Split('\n').Where(l => l.StartsWith("data: ", StringComparison.Ordinal)).Select(l => l[6..]).ToList();
            Check(status2 == 200 && type2?.StartsWith("text/event-stream", StringComparison.Ordinal) == true, $"2: status {status2}, type {type2}");
            Check(body2.Contains(": keep-alive", StringComparison.Ordinal), "2: no SSE keep-alive comment was sent while the agent was working");
            Check(dataLines.Count == 3 && dataLines[^1] == "[DONE]", $"2: SSE data lines were [{string.Join(" | ", dataLines)}]");
            if (dataLines.Count == 3)
            {
                var firstChunk = JsonNode.Parse(dataLines[0]);
                var lastChunk = JsonNode.Parse(dataLines[1]);
                Check(S(firstChunk?["object"]) == "chat.completion.chunk" && S(firstChunk?["choices"]?[0]?["delta"]?["content"]) == "Streamed answer.",
                    "2: first chunk lacks the answer delta");
                Check(S(lastChunk?["choices"]?[0]?["finish_reason"]) == "stop", "2: final chunk lacks finish_reason");
                Check(dataLines.Take(2).All(l => JsonNode.Parse(l) is JsonObject chunk && !chunk.ContainsKey("usage")),
                    $"2: a chunk carried usage although stream_options.include_usage was not set: [{string.Join(" | ", dataLines)}]");
            }

            // 2b. stream_options.include_usage: the usage arrives in one more chunk with no choices, as OpenAI sends it
            inference.Then(FakeChatInference.Text("Counted answer.", promptTokens: 12, completionTokens: 4));
            var (status2b, body2b, _) = await PostAsync(client,
                """{"model":"agent-small","stream":true,"stream_options":{"include_usage":true},"messages":[{"role":"user","content":"Say something"}]}""", ct);
            var usageLines = body2b.Split('\n').Where(l => l.StartsWith("data: ", StringComparison.Ordinal)).Select(l => l[6..]).ToList();
            Check(status2b == 200 && usageLines.Count == 4 && usageLines[^1] == "[DONE]", $"2b: SSE data lines were [{string.Join(" | ", usageLines)}]");
            if (usageLines.Count == 4)
            {
                var chunks = usageLines.Take(3).Select(l => JsonNode.Parse(l)!.AsObject()).ToList();
                Check(chunks.Take(2).All(c => c.ContainsKey("usage") && c["usage"] is null) && S(chunks[1]["choices"]?[0]?["finish_reason"]) == "stop",
                    $"2b: the answer and finish chunks must carry \"usage\": null: [{string.Join(" | ", usageLines)}]");
                Check(chunks[2]["choices"] is JsonArray { Count: 0 } &&
                      chunks[2]["usage"]?["prompt_tokens"]?.GetValue<long>() == 12 &&
                      chunks[2]["usage"]?["completion_tokens"]?.GetValue<long>() == 4 &&
                      chunks[2]["usage"]?["total_tokens"]?.GetValue<long>() == 16,
                    $"2b: the usage chunk was {usageLines[2]}");
            }

            // 2c. A refusal (null content) stays a refusal when streamed, as it does in a JSON response
            static JsonObject Refusal()
            {
                var refusal = FakeChatInference.Text("unused");
                refusal["choices"]![0]!["message"] = new JsonObject
                {
                    ["role"] = "assistant",
                    ["content"] = null,
                    ["refusal"] = "I can't help with that."
                };
                return refusal;
            }

            inference.Then(Refusal()).Then(Refusal());
            var (status2c, body2c, _) = await PostAsync(client,
                """{"model":"agent-small","stream":true,"messages":[{"role":"user","content":"Help me with something unsafe"}]}""", ct);
            var refusalDelta = body2c.Split('\n')
                .Where(l => l.StartsWith("data: {", StringComparison.Ordinal))
                .Select(l => JsonNode.Parse(l[6..])?["choices"]?[0]?["delta"])
                .FirstOrDefault();
            Check(status2c == 200 && S(refusalDelta?["refusal"]) == "I can't help with that." && refusalDelta?["content"] is null,
                $"2c: the streamed answer delta was {refusalDelta?.ToJsonString() ?? "missing"}, expected the refusal with null content");
            var (status2d, body2d, _) = await PostAsync(client,
                """{"model":"agent-small","messages":[{"role":"user","content":"Help me with something unsafe"}]}""", ct);
            Check(status2d == 200 && S(JsonNode.Parse(body2d)?["choices"]?[0]?["message"]?["refusal"]) == "I can't help with that.",
                $"2c: the JSON refusal response was {body2d}");

            // 2e. Token log probabilities stay with the answer when streamed, as they do in a JSON response
            static JsonObject WithLogprobs()
            {
                var answer = FakeChatInference.Text("Hi.");
                answer["choices"]![0]!["logprobs"] = JsonNode.Parse(
                    """{"content":[{"token":"Hi.","logprob":-0.25,"bytes":[72,105,46],"top_logprobs":[]}],"refusal":null}""");
                return answer;
            }

            inference.Then(WithLogprobs()).Then(WithLogprobs());
            var (status2e, body2e, _) = await PostAsync(client,
                """{"model":"agent-small","stream":true,"logprobs":true,"messages":[{"role":"user","content":"Say hi"}]}""", ct);
            var streamedLogprobs = body2e.Split('\n')
                .Where(l => l.StartsWith("data: {", StringComparison.Ordinal))
                .Select(l => JsonNode.Parse(l[6..])?["choices"]?[0]?["logprobs"])
                .FirstOrDefault(p => p is not null);
            Check(status2e == 200 && S(streamedLogprobs?["content"]?[0]?["token"]) == "Hi." &&
                  inference.Requests[^1]["logprobs"]?.GetValue<bool>() == true,
                $"2e: the streamed log probabilities were {streamedLogprobs?.ToJsonString() ?? "missing"} (stream {body2e})");
            var (status2f, body2f, _) = await PostAsync(client,
                """{"model":"agent-small","logprobs":true,"messages":[{"role":"user","content":"Say hi"}]}""", ct);
            Check(status2f == 200 && S(JsonNode.Parse(body2f)?["choices"]?[0]?["logprobs"]?["content"]?[0]?["token"]) == "Hi.",
                $"2e: the JSON response lost its log probabilities: {body2f}");

            // 2g. A request deadline must produce a complete JSON or SSE error, not a truncated body.
            config.Agent.RequestTimeoutSeconds = 1;
            inference.Delay = TimeSpan.FromSeconds(10);
            var (timeoutStatus, timeoutBody, _) = await PostAsync(client, """{"model":"agent-small","messages":[{"role":"user","content":"slow"}]}""", ct);
            Check(timeoutStatus == 504 && ErrorType(timeoutBody) == "request_timeout",
                $"2g: the request deadline returned status {timeoutStatus}, body {timeoutBody}, expected a JSON 504 request_timeout");
            var (streamTimeoutStatus, streamTimeoutBody, _) = await PostAsync(client, """{"model":"agent-small","stream":true,"messages":[{"role":"user","content":"slow"}]}""", ct);
            Check(streamTimeoutStatus == 200 && streamTimeoutBody.Contains("request_timeout", StringComparison.Ordinal) &&
                  streamTimeoutBody.EndsWith("data: [DONE]\n\n", StringComparison.Ordinal),
                $"2g: the streamed request deadline omitted its error or DONE terminator (status {streamTimeoutStatus}, body {streamTimeoutBody})");
            config.Agent.RequestTimeoutSeconds = 600;
            inference.Delay = TimeSpan.Zero;

            // 3. Passthrough stream when the client brings its own tools
            const string upstreamSse = "data: {\"choices\":[{\"delta\":{\"content\":\"hi\"}}]}\n\ndata: [DONE]\n\n";
            var upstreamRequestContent = new TrackingContent("{}");
            inference.RawResponder = _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(upstreamSse, Encoding.UTF8, "text/event-stream"),
                RequestMessage = new HttpRequestMessage(HttpMethod.Post, "http://upstream.invalid/chat/completions") { Content = upstreamRequestContent }
            };
            var before = inference.Requests.Count;
            var (status3, body3, type3) = await PostAsync(client,
                """{"model":"agent-small","stream":true,"tools":[{"type":"function","function":{"name":"client_tool","parameters":{"type":"object"}}}],"messages":[{"role":"user","content":"hi"}]}""", ct);
            Check(status3 == 200 && type3?.StartsWith("text/event-stream", StringComparison.Ordinal) == true && body3 == upstreamSse,
                $"3: passthrough stream altered (status {status3}, type {type3}, body '{body3}')");
            var forwarded = inference.Requests.Count > before ? inference.Requests[^1] : null;
            Check(S(forwarded?["model"]) == "ollama/gpt-oss:20b" && forwarded?["tools"] is JsonArray,
                "3: passthrough request was not rewritten to the inference model with client tools intact");
            Check(upstreamRequestContent.Disposed, "3: the upstream request message was not disposed with the passthrough response");

            // 3b. The legacy function_call "none" opts out of function calling: passed through, no gateway tools offered
            var passthroughCalls = 0;
            inference.RawResponder = _ =>
            {
                passthroughCalls++;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(FakeChatInference.Text("No tools used.").ToJsonString(), Encoding.UTF8, "application/json")
                };
            };
            var beforeLegacy = inference.Requests.Count;
            var (status3b, body3b, _) = await PostAsync(client,
                """{"model":"agent-small","function_call":"none","messages":[{"role":"user","content":"Weather in Oslo?"}]}""", ct);
            var legacyUpstream = inference.Requests.Skip(beforeLegacy).ToList();
            Check(status3b == 200 && passthroughCalls == 1 && legacyUpstream.Count == 1 &&
                  !legacyUpstream[0].ContainsKey("tools") && S(legacyUpstream[0]["function_call"]) == "none",
                $"3b: function_call 'none' was not passed through without gateway tools (status {status3b}, passthrough calls {passthroughCalls}, " +
                $"upstream requests [{string.Join(" | ", legacyUpstream.Select(r => r.ToJsonString()))}], body {body3b})");

            // 3c. Client tools in the wrong shape are a 400: no inference call, and no gateway tool runs in their place
            var beforeMalformed = (Requests: inference.Requests.Count, Calls: source.Calls.Count);
            var (status3c, body3c, _) = await PostAsync(client,
                """{"model":"agent-small","tools":{},"messages":[{"role":"user","content":"Weather in Oslo?"}]}""", ct);
            Check(status3c == 400 && ErrorType(body3c) == "invalid_request_error" &&
                  inference.Requests.Count == beforeMalformed.Requests && source.Calls.Count == beforeMalformed.Calls,
                $"3c: 'tools': {{}} returned status {status3c}, body {body3c}, with {inference.Requests.Count - beforeMalformed.Requests} " +
                $"inference request(s) and {source.Calls.Count - beforeMalformed.Calls} tool call(s)");

            // 3d. A supplied model that is not a string is a 400; the default model stands in only for an omitted one
            var beforeBadModel = inference.Requests.Count;
            var (status3d, body3d, _) = await PostAsync(client, """{"model":42,"messages":[{"role":"user","content":"hi"}]}""", ct);
            Check(status3d == 400 && ErrorType(body3d) == "invalid_request_error" && inference.Requests.Count == beforeBadModel,
                $"3d: 'model': 42 returned status {status3d}, body {body3d}, with {inference.Requests.Count - beforeBadModel} inference request(s)");

            // 4. Invalid JSON
            var (status4, body4, _) = await PostAsync(client, "{not json", ct);
            Check(status4 == 400 && ErrorType(body4) == "invalid_request_error", $"4: status {status4}, body {body4}");

            // 4b. Duplicate properties, at the top level or nested, are invalid JSON too
            foreach (var duplicate in new[]
                     {
                         """{"model":"agent-small","messages":[{"role":"user","content":"hi"}],"messages":[{"role":"user","content":"again"}]}""",
                         """{"model":"agent-small","messages":[{"role":"user","role":"system","content":"hi"}]}"""
                     })
            {
                var (status4b, body4b, _) = await PostAsync(client, duplicate, ct);
                Check(status4b == 400 && ErrorType(body4b) == "invalid_request_error", $"4b: {duplicate} returned status {status4b}, body '{body4b}'");
            }

            // 5. Unknown model
            var (status5, body5, _) = await PostAsync(client, """{"model":"nope","messages":[{"role":"user","content":"hi"}]}""", ct);
            Check(status5 == 404 && ErrorType(body5) == "model_not_found", $"5: status {status5}, body {body5}");

            // 6. Upstream failure (no scripted response left)
            var (status6, body6, _) = await PostAsync(client, """{"model":"agent-small","messages":[{"role":"user","content":"hi"}]}""", ct);
            Check(status6 == 502 && ErrorType(body6) == "upstream_error", $"6: status {status6}, body {body6}");

            // 7. Models list
            var models = await client.GetStringAsync("/v1/models", ct);
            var model0 = JsonNode.Parse(models)?["data"]?[0];
            Check(S(model0?["id"]) == "agent-small" && S(model0?["description"]) == "Small agent", $"7: models body {models}");

            // 8. Plugin not ready
            ready = false;
            var (status8, body8, _) = await PostAsync(client, """{"model":"agent-small","messages":[{"role":"user","content":"hi"}]}""", ct);
            Check(status8 == 503 && ErrorType(body8) == "service_unavailable", $"8: status {status8}, body {body8}");
            using (var modelsNotReady = await client.GetAsync("/v1/models", ct))
            {
                var body = await modelsNotReady.Content.ReadAsStringAsync(ct);
                Check((int)modelsNotReady.StatusCode == 503 && ErrorType(body) == "service_unavailable",
                    $"8: /v1/models advertised models while the plugin was not ready (status {(int)modelsNotReady.StatusCode}, body {body})");
            }

            // 9. Agent disabled in configuration
            ready = true;
            config.Agent.Enabled = false;
            var (status9, _, _) = await PostAsync(client, """{"model":"agent-small","messages":[{"role":"user","content":"hi"}]}""", ct);
            using (var modelsDisabled = await client.GetAsync("/v1/models", ct))
            {
                Check(status9 == 503 && (int)modelsDisabled.StatusCode == 503,
                    $"9: disabled agent returned chat {status9} and models {(int)modelsDisabled.StatusCode}, expected 503 for both");
            }
        }
        catch (Exception ex)
        {
            errors.Add($"Endpoint test failed: {ex}");
        }
        finally
        {
            await app.StopAsync(CancellationToken.None);
        }

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Agent endpoints serve JSON, SSE, passthrough, and errors correctly over HTTP" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    private static async Task<(int Status, string Body, string? ContentType)> PostAsync(HttpClient client, string json, CancellationToken ct)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await client.PostAsync("/v1/chat/completions", content, ct);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct), response.Content.Headers.ContentType?.ToString());
    }

    private static string? ErrorType(string body)
    {
        try
        {
            return AgentLoop.GetString(JsonNode.Parse(body)?["error"]?["type"]);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
