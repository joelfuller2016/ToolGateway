using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Agent;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.Tests.Agent;

/// <summary>
/// Drives <see cref="AgentLoop"/> against a scripted inference endpoint and in-memory tool sources:
/// tool execution, corrective errors, budgets, id normalization, passthrough, and model resolution.
/// </summary>
public sealed class AgentLoopTest : IPluginTest<ToolAgentPlugin>
{
    public string TestName => "agent-loop";
    public string Description => "Runs the server-side tool loop: execution, invalid-call handling, round/call budgets, passthrough, and model resolution";
    public TestCategory Category => TestCategory.Unit;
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

        // --- A. Tool call executed, then final answer --------------------------
        await using (var h = Harness.Create())
        {
            h.Inference
                .Then(FakeChatInference.ToolCalls(("c1", "weather__get_weather", """{"city":"Oslo"}""")))
                .Then(FakeChatInference.Text("It is sunny in Oslo."));
            var request = Json("""{"model":"agent-small","messages":[{"role":"user","content":"What is the weather in Oslo?"}],"temperature":0.1,"user":"u-1","tool_trace":true}""");
            var prep = h.Loop.Prepare(request);
            Check(prep.IsValid && prep.Mode == AgentMode.Agent && prep.InferenceModel == "ollama/gpt-oss:20b" && prep.IncludeTrace,
                $"Unexpected preparation: {prep}");

            var result = await h.Loop.RunAsync(request, prep, ct);
            Check(result.Content == "It is sunny in Oslo.", $"A: final content was '{result.Content}'");
            Check(h.Inference.Requests.Count == 2, $"A: expected 2 inference calls, got {h.Inference.Requests.Count}");

            if (h.Inference.Requests.Count >= 2)
            {
                var first = h.Inference.Requests[0];
                Check(S(first["model"]) == "ollama/gpt-oss:20b", "A: inference model not forwarded");
                Check(first["stream"]?.GetValue<bool>() == false, "A: stream was not forced to false");
                var offered = (first["tools"] as JsonArray)?.Select(t => S(t?["function"]?["name"])).ToList() ?? [];
                Check(offered.Contains("weather__get_weather") && offered.Contains("weather__get_forecast"),
                    $"A: offered tools were [{string.Join(", ", offered)}]");
                Check(S(first["tool_choice"]) == "auto", "A: tool_choice was not 'auto'");
                Check(first["temperature"]?.GetValue<double>() == 0.1, "A: client temperature was not preserved");
                Check(S(first["user"]) == "u-1", "A: unrelated client field was not forwarded");
                Check(!first.ContainsKey("tool_trace"), "A: gateway-only tool_trace field was forwarded upstream");
                Check(S(((JsonArray)first["messages"]!)[0]?["role"]) == "system", "A: system prompt not prepended when tools are offered");

                var followUp = ((JsonArray)h.Inference.Requests[1]["messages"]!).OfType<JsonObject>().ToList();
                var assistant = followUp.FirstOrDefault(m => S(m["role"]) == "assistant");
                var toolMessage = followUp.FirstOrDefault(m => S(m["role"]) == "tool");
                Check(S((assistant?["tool_calls"] as JsonArray)?[0]?["id"]) == "c1", "A: assistant tool_calls message missing from follow-up request");
                Check(S(toolMessage?["tool_call_id"]) == "c1" && S(toolMessage?["content"]) == "Sunny in Oslo",
                    $"A: tool result message wrong: {toolMessage?.ToJsonString()}");
            }

            Check(h.Source.Calls.Count == 1 && h.Source.Calls[0].Tool == "get_weather", "A: tool source not called with the original tool name");
            Check(S(result.Response["model"]) == "agent-small", "A: response model is not the requested agent model");
            var usage = result.Response["usage"];
            Check(usage?["prompt_tokens"]?.GetValue<long>() == 30 && usage?["completion_tokens"]?.GetValue<long>() == 8 &&
                  usage?["total_tokens"]?.GetValue<long>() == 38, $"A: usage not summed: {usage?.ToJsonString()}");
            Check(S((result.Response["tool_trace"]?["calls"] as JsonArray)?[0]?["name"]) == "weather__get_weather", "A: tool_trace missing executed call");
            var finalChoice = result.Response["choices"]?[0];
            Check((finalChoice?["message"] as JsonObject)?.ContainsKey("tool_calls") == false, "A: final message still contains tool_calls");
            Check(S(finalChoice?["finish_reason"]) == "stop", "A: finish_reason was not 'stop'");
        }

        // --- A2. The tool-call turn is replayed with the model's own fields; only its tool calls are normalized ---
        await using (var h = Harness.Create())
        {
            var withReasoning = FakeChatInference.ToolCalls((null, "weather__get_weather", """{"city":"Oslo"}"""));
            var upstreamTurn = (JsonObject)withReasoning["choices"]![0]!["message"]!;
            upstreamTurn["reasoning_content"] = "The user wants the weather in Oslo, so I call the weather tool.";
            upstreamTurn["provider_state"] = new JsonObject { ["signature"] = "sig-123" };
            h.Inference.Then(withReasoning).Then(FakeChatInference.Text("Sunny in Oslo."));
            var request = Json("""{"model":"agent-small","messages":[{"role":"user","content":"What is the weather in Oslo?"}]}""");
            await h.Loop.RunAsync(request, h.Loop.Prepare(request), ct);

            var replayed = h.Inference.Requests.Count == 2
                ? ((JsonArray)h.Inference.Requests[1]["messages"]!).OfType<JsonObject>().FirstOrDefault(m => S(m["role"]) == "assistant")
                : null;
            Check(S(replayed?["reasoning_content"]) == "The user wants the weather in Oslo, so I call the weather tool." &&
                  S(replayed?["provider_state"]?["signature"]) == "sig-123",
                $"A2: the replayed tool-call turn lost the model's own fields: {replayed?.ToJsonString() ?? "no follow-up request"}");
            Check(S((replayed?["tool_calls"] as JsonArray)?[0]?["id"]) is { Length: > 0 },
                $"A2: the replayed tool call was not normalized (no id): {replayed?.ToJsonString() ?? "no follow-up request"}");
        }

        // --- B. Invalid calls get corrective errors; tools withheld past the budget ---
        await using (var h = Harness.Create(o => o.MaxInvalidToolCalls = 1))
        {
            h.Inference
                .Then(FakeChatInference.ToolCalls(
                    ("u1", "weather__nope", "{}"),
                    ("u2", "weather__get_weather", "{not json"),
                    ("u3", "weather__get_weather", "{}")))
                .Then(FakeChatInference.Text("Sorry, I could not check."));
            var request = Json("""{"messages":[{"role":"user","content":"weather?"}]}""");
            var prep = h.Loop.Prepare(request);
            Check(prep.RequestedModel == "agent-small", "B: default model was not applied");
            var result = await h.Loop.RunAsync(request, prep, ct);

            if (h.Inference.Requests.Count >= 2)
            {
                var messages = ((JsonArray)h.Inference.Requests[1]["messages"]!).OfType<JsonObject>().ToList();
                string? ToolContent(string id) => messages.Where(m => S(m["tool_call_id"]) == id).Select(m => S(m["content"])).FirstOrDefault();
                Check(ToolContent("u1")?.Contains("unknown tool 'weather__nope'", StringComparison.Ordinal) == true, $"B: unknown tool message: {ToolContent("u1")}");
                Check(ToolContent("u2")?.Contains("must be a JSON object", StringComparison.Ordinal) == true, $"B: malformed arguments message: {ToolContent("u2")}");
                Check(ToolContent("u3")?.Contains("Missing required argument", StringComparison.Ordinal) == true, $"B: missing argument message: {ToolContent("u3")}");
                Check(!h.Inference.Requests[1].ContainsKey("tools"), "B: tools were still offered after the invalid-call budget was exceeded");
            }
            else
            {
                errors.Add($"B: expected 2 inference calls, got {h.Inference.Requests.Count}");
            }

            Check(h.Source.Calls.Count == 0, "B: invalid calls reached the tool source");
            Check(result.Trace.Count == 3 && result.Trace.All(t => t.IsError), "B: trace does not record three failed calls");
            Check(result.Content == "Sorry, I could not check.", $"B: final content was '{result.Content}'");
        }

        // --- B2. The invalid-call budget is exact: tools are withheld once the count reaches the limit ---
        await using (var h = Harness.Create(o => o.MaxInvalidToolCalls = 2))
        {
            h.Inference
                .Then(FakeChatInference.ToolCalls(("v1", "weather__nope", "{}")))  // 1 invalid call: below the limit
                .Then(FakeChatInference.ToolCalls(("v2", "weather__nope", "{}")))  // 2 invalid calls: limit reached
                .Then(FakeChatInference.Text("Done."));
            var request = Json("""{"messages":[{"role":"user","content":"weather?"}]}""");
            await h.Loop.RunAsync(request, h.Loop.Prepare(request), ct);

            Check(h.Inference.Requests.Count == 3, $"B2: expected 3 inference calls, got {h.Inference.Requests.Count}");
            if (h.Inference.Requests.Count == 3)
            {
                Check(h.Inference.Requests[1].ContainsKey("tools"), "B2: tools were withheld after 1 invalid call although the limit is 2");
                Check(!h.Inference.Requests[2].ContainsKey("tools"), "B2: tools were still offered after exactly MaxInvalidToolCalls invalid calls");
            }
        }

        // --- C. Round budget forces a tool-free final answer ------------------
        await using (var h = Harness.Create(o => o.MaxToolRounds = 2))
        {
            h.Inference
                .Then(FakeChatInference.ToolCalls(("r1", "weather__get_weather", """{"city":"Oslo"}""")))
                .Then(FakeChatInference.ToolCalls(("r2", "weather__get_weather", """{"city":"Bergen"}""")))
                .Then(FakeChatInference.Text("Oslo and Bergen are sunny."));
            var request = Json("""{"model":"agent-small","messages":[{"role":"user","content":"Weather in Oslo and Bergen?"}]}""");
            var result = await h.Loop.RunAsync(request, h.Loop.Prepare(request), ct);

            Check(h.Inference.Requests.Count == 3, $"C: expected 3 inference calls, got {h.Inference.Requests.Count}");
            if (h.Inference.Requests.Count == 3)
            {
                var last = h.Inference.Requests[2];
                var lastMessages = (JsonArray)last["messages"]!;
                Check(!last.ContainsKey("tools"), "C: the forced final call still offered tools");
                Check(S(lastMessages[lastMessages.Count - 1]?["content"]) == AgentLoop.BudgetExhaustedPrompt, "C: budget-exhausted prompt not appended");
            }

            Check(h.Source.Calls.Count == 2, $"C: expected 2 tool executions, got {h.Source.Calls.Count}");
            Check(result.InferenceCalls == 3 && result.Content == "Oslo and Bergen are sunny.", $"C: result was '{result.Content}' after {result.InferenceCalls} calls");
        }

        // --- C2. A forced final answer that only requests more tools is an inference error, not an empty answer ---
        await using (var h = Harness.Create(o => o.MaxToolRounds = 1))
        {
            h.Inference
                .Then(FakeChatInference.ToolCalls(("f1", "weather__get_weather", """{"city":"Oslo"}""")))
                .Then(FakeChatInference.ToolCalls(("f2", "weather__get_weather", """{"city":"Bergen"}""")));
            var request = Json("""{"model":"agent-small","messages":[{"role":"user","content":"Weather in Oslo and Bergen?"}]}""");
            try
            {
                var result = await h.Loop.RunAsync(request, h.Loop.Prepare(request), ct);
                errors.Add($"C2: a forced final answer with only tool calls was returned as content '{result.Content}' " +
                           $"with finish_reason '{S(result.Response["choices"]?[0]?["finish_reason"])}'");
            }
            catch (InferenceException ex)
            {
                Check(ex.Message.Contains("tool budget was exhausted", StringComparison.Ordinal), $"C2: error was '{ex.Message}'");
            }

            Check(h.Source.Calls.Count == 1, $"C2: expected only the first round's call to run, got {h.Source.Calls.Count}");
        }

        // A forced final answer that has text alongside stray tool calls keeps the text and drops the calls.
        await using (var h = Harness.Create(o => o.MaxToolRounds = 1))
        {
            var answerWithCalls = FakeChatInference.ToolCalls(("g2", "weather__get_weather", """{"city":"Bergen"}"""));
            answerWithCalls["choices"]![0]!["message"]!["content"] = "Oslo is sunny.";
            h.Inference
                .Then(FakeChatInference.ToolCalls(("g1", "weather__get_weather", """{"city":"Oslo"}""")))
                .Then(answerWithCalls);
            var request = Json("""{"model":"agent-small","messages":[{"role":"user","content":"Weather in Oslo and Bergen?"}]}""");
            var result = await h.Loop.RunAsync(request, h.Loop.Prepare(request), ct);
            var choice = result.Response["choices"]?[0];
            Check(result.Content == "Oslo is sunny." && (choice?["message"] as JsonObject)?.ContainsKey("tool_calls") == false &&
                  S(choice?["finish_reason"]) == "stop",
                $"C2: a forced final answer with text was not returned as that text: {result.Response.ToJsonString()}");
        }

        // --- C3. The total completion budget reserves one final answer even with a larger round limit ---
        await using (var h = Harness.Create(o => { o.MaxToolRounds = 5; o.MaxModelCalls = 2; }))
        {
            h.Inference.Then(FakeChatInference.ToolCalls(("limited", "weather__get_weather", """{"city":"Oslo"}""")))
                .Then(FakeChatInference.Text("Sunny in Oslo."));
            var request = Json("""{"model":"agent-small","messages":[{"role":"user","content":"Weather in Oslo?"}]}""");
            var result = await h.Loop.RunAsync(request, h.Loop.Prepare(request), ct);
            Check(result.InferenceCalls == 2 && h.Source.Calls.Count == 1,
                $"C3: MaxModelCalls 2 did not cap the rounds: {result.InferenceCalls} inference call(s), {h.Source.Calls.Count} tool call(s)");
            Check(!h.Inference.Requests.Last().ContainsKey("tools"), "C3: the reserved final answer still offered tools");
        }

        // --- C4. One permitted model call leaves no tool round: a plain completion of the original messages ---
        // No catalog listing or tool selection runs, and neither the tool prompt nor the budget notice is added.
        await using (var h = Harness.Create(o => o.MaxModelCalls = 1))
        {
            h.Inference.Then(FakeChatInference.Text("Probably sunny."));
            var request = Json("""{"model":"agent-small","messages":[{"role":"user","content":"Weather in Oslo?"}],"tool_trace":true}""");
            var result = await h.Loop.RunAsync(request, h.Loop.Prepare(request), ct);
            var sent = h.Inference.Requests.Count == 1 ? h.Inference.Requests[0] : null;
            Check(sent is not null && !sent.ContainsKey("tools") && JsonNode.DeepEquals(sent["messages"], request["messages"]),
                $"C4: with one model call, {h.Inference.Requests.Count} request(s) were sent instead of the original messages without tools: " +
                string.Join(" | ", h.Inference.Requests.Select(r => r.ToJsonString())));
            Check(h.Source.ListCount == 0, $"C4: the tool catalog was listed {h.Source.ListCount} time(s) although no tool can be offered");
            Check(result.Content == "Probably sunny." && result.InferenceCalls == 1 && result.SelectionMethod == "none" && result.SelectedTools.Count == 0,
                $"C4: result '{result.Content}' after {result.InferenceCalls} call(s), selection '{result.SelectionMethod}' [{string.Join(", ", result.SelectedTools)}]");
        }

        // A tool request is all the single call returned: an inference error, and no tool runs.
        await using (var h = Harness.Create(o => o.MaxModelCalls = 1))
        {
            h.Inference.Then(FakeChatInference.ToolCalls(("o1", "weather__get_weather", """{"city":"Oslo"}""")));
            var request = Json("""{"model":"agent-small","messages":[{"role":"user","content":"Weather in Oslo?"}]}""");
            try
            {
                var result = await h.Loop.RunAsync(request, h.Loop.Prepare(request), ct);
                errors.Add($"C4: a tool request from the only permitted call was returned as content '{result.Content}'");
            }
            catch (InferenceException)
            {
                // expected
            }

            Check(h.Source.Calls.Count == 0 && h.Inference.Requests.Count == 1,
                $"C4: {h.Source.Calls.Count} tool call(s) and {h.Inference.Requests.Count} inference request(s) after a tool request with one model call");
        }

        // --- D. Missing ids are generated; calls beyond the per-step cap are skipped ---
        await using (var h = Harness.Create(o => o.MaxToolCallsPerRound = 1))
        {
            h.Inference
                .Then(FakeChatInference.ToolCalls((null, "weather__get_weather", """{"city":"Rome"}"""), (null, "weather__get_weather", """{"city":"Paris"}""")))
                .Then(FakeChatInference.Text("Rome is sunny."));
            var request = Json("""{"model":"agent-small","messages":[{"role":"user","content":"Weather in Rome and Paris?"}]}""");
            await h.Loop.RunAsync(request, h.Loop.Prepare(request), ct);

            if (h.Inference.Requests.Count >= 2)
            {
                var messages = ((JsonArray)h.Inference.Requests[1]["messages"]!).OfType<JsonObject>().ToList();
                var ids = (messages.First(m => S(m["role"]) == "assistant")["tool_calls"] as JsonArray)!.Select(c => S(c?["id"])).ToList();
                var toolMessages = messages.Where(m => S(m["role"]) == "tool").ToList();
                Check(ids.Count == 2 && ids.All(id => !string.IsNullOrWhiteSpace(id)) && ids.Distinct().Count() == 2,
                    "D: missing tool call ids were not generated uniquely");
                Check(toolMessages.Count == 2 && toolMessages.Select(m => S(m["tool_call_id"])).SequenceEqual(ids),
                    "D: every tool call id must have a matching tool message in order");
                Check(toolMessages.Count == 2 && S(toolMessages[1]["content"])?.StartsWith("Skipped", StringComparison.Ordinal) == true,
                    "D: call beyond MaxToolCallsPerRound was not skipped");
            }
            else
            {
                errors.Add($"D: expected 2 inference calls, got {h.Inference.Requests.Count}");
            }

            Check(h.Source.Calls.Count == 1, $"D: expected 1 tool execution, got {h.Source.Calls.Count}");
        }

        // --- D2. Duplicate upstream ids are regenerated so each tool message answers one call ---
        await using (var h = Harness.Create())
        {
            h.Inference
                .Then(FakeChatInference.ToolCalls(("dup", "weather__get_weather", """{"city":"Rome"}"""), ("dup", "weather__get_weather", """{"city":"Paris"}""")))
                .Then(FakeChatInference.Text("Both are sunny."));
            var request = Json("""{"model":"agent-small","messages":[{"role":"user","content":"Weather in Rome and Paris?"}]}""");
            await h.Loop.RunAsync(request, h.Loop.Prepare(request), ct);

            if (h.Inference.Requests.Count >= 2)
            {
                var messages = ((JsonArray)h.Inference.Requests[1]["messages"]!).OfType<JsonObject>().ToList();
                var ids = (messages.First(m => S(m["role"]) == "assistant")["tool_calls"] as JsonArray)!.Select(c => S(c?["id"])).ToList();
                var toolIds = messages.Where(m => S(m["role"]) == "tool").Select(m => S(m["tool_call_id"])).ToList();
                Check(ids.Count == 2 && ids[0] == "dup" && ids[1] is { Length: > 0 } && ids[1] != "dup",
                    $"D2: duplicate tool call id was not regenerated: [{string.Join(", ", ids)}]");
                Check(toolIds.SequenceEqual(ids), $"D2: tool message ids [{string.Join(", ", toolIds)}] do not match call ids [{string.Join(", ", ids)}]");
            }
            else
            {
                errors.Add($"D2: expected 2 inference calls, got {h.Inference.Requests.Count}");
            }
        }

        // --- D3. A completion cut off at the token limit or stopped by a content filter runs none of its calls ---
        foreach (var reason in new[] { "length", "content_filter" })
        {
            await using var h = Harness.Create();
            // get_forecast has no required arguments, so a cut-off call with empty arguments would otherwise run.
            var incomplete = FakeChatInference.ToolCalls(("t1", "weather__get_forecast", ""));
            incomplete["choices"]![0]!["finish_reason"] = reason;
            h.Inference.Then(incomplete).Then(FakeChatInference.Text("Rain expected."));
            var request = Json("""{"model":"agent-small","messages":[{"role":"user","content":"What is the weather forecast?"}]}""");
            try
            {
                var result = await h.Loop.RunAsync(request, h.Loop.Prepare(request), ct);
                errors.Add($"D3 ({reason}): the run returned '{result.Content}' instead of failing");
            }
            catch (InferenceException ex)
            {
                Check(ex.Message.Contains($"finish_reason '{reason}'", StringComparison.Ordinal), $"D3 ({reason}): error was '{ex.Message}'");
            }

            Check(h.Source.Calls.Count == 0, $"D3 ({reason}): {h.Source.Calls.Count} call(s) from an incomplete completion reached the tool source");
        }

        // --- D4. A completion that reports tool calls but has none that can run and no answer is an error ---
        foreach (var (label, finishReason, toolCalls) in new (string, string, JsonNode?)[]
                 {
                     ("tool_calls missing", "tool_calls", null),
                     ("tool_calls empty", "tool_calls", new JsonArray()),
                     ("no call objects", "stop", new JsonArray(1, "x"))
                 })
        {
            await using var h = Harness.Create();
            var reported = FakeChatInference.Text("unused");
            var choice = (JsonObject)reported["choices"]![0]!;
            choice["finish_reason"] = finishReason;
            var message = new JsonObject { ["role"] = "assistant", ["content"] = null };
            if (toolCalls is not null)
                message["tool_calls"] = toolCalls;
            choice["message"] = message;
            h.Inference.Then(reported).Then(FakeChatInference.Text("A later answer."));
            var request = Json("""{"model":"agent-small","messages":[{"role":"user","content":"What is the weather in Oslo?"}]}""");
            try
            {
                var result = await h.Loop.RunAsync(request, h.Loop.Prepare(request), ct);
                errors.Add($"D4 ({label}): the run returned '{result.Content}' with finish_reason '{S(result.Response["choices"]?[0]?["finish_reason"])}' instead of failing");
            }
            catch (InferenceException ex)
            {
                Check(ex.Message.Contains("no call that can run", StringComparison.Ordinal), $"D4 ({label}): error was '{ex.Message}'");
            }

            Check(h.Source.Calls.Count == 0 && h.Inference.Requests.Count == 1,
                $"D4 ({label}): {h.Source.Calls.Count} tool call(s) and {h.Inference.Requests.Count} inference request(s); expected none and 1");
        }

        // With an answer beside it, a finish_reason of "tool_calls" and no calls is the answer.
        await using (var h = Harness.Create())
        {
            var mislabelled = FakeChatInference.Text("Sunny in Oslo.");
            mislabelled["choices"]![0]!["finish_reason"] = "tool_calls";
            h.Inference.Then(mislabelled);
            var request = Json("""{"model":"agent-small","messages":[{"role":"user","content":"What is the weather in Oslo?"}]}""");
            var result = await h.Loop.RunAsync(request, h.Loop.Prepare(request), ct);
            Check(result.Content == "Sunny in Oslo." && S(result.Response["choices"]?[0]?["finish_reason"]) == "stop",
                $"D4: an answer with finish_reason 'tool_calls' and no calls was not returned as the answer: {result.Response.ToJsonString()}");
        }

        // --- E. Empty catalog: no tools, no system prompt; content arrays supported ---
        await using (var h = Harness.Create(tools: []))
        {
            h.Inference.Then(FakeChatInference.Text("Hello!"));
            var request = Json("""{"model":"agent-small","messages":[{"role":"user","content":[{"type":"text","text":"Say hi"}]}]}""");
            var result = await h.Loop.RunAsync(request, h.Loop.Prepare(request), ct);
            var first = h.Inference.Requests.FirstOrDefault();
            Check(first is not null && !first.ContainsKey("tools") && S(((JsonArray)first["messages"]!)[0]?["role"]) == "user",
                "E: tools or a system prompt were added although the catalog is empty");
            Check(result.Content == "Hello!" && result.SelectionMethod == "all", $"E: content '{result.Content}', selection '{result.SelectionMethod}'");
        }

        // --- F. Preparation: passthrough, flags, and model resolution --------
        await using (var h = Harness.Create())
        {
            var passthrough = Json("""{"model":"agent-small","messages":[{"role":"user","content":"hi"}],"tools":[{"type":"function","function":{"name":"client_tool","parameters":{"type":"object"}}}],"tool_trace":true}""");
            var p = h.Loop.Prepare(passthrough);
            Check(p.IsValid && p.Mode == AgentMode.Passthrough, "F: client-supplied tools did not select passthrough mode");
            var body = h.Loop.BuildPassthroughBody(passthrough, p);
            Check(S(body["model"]) == "ollama/gpt-oss:20b" && body["tools"] is JsonArray { Count: 1 } && !body.ContainsKey("tool_trace"),
                $"F: passthrough body not rewritten correctly: {body.ToJsonString()}");
            Check(h.Loop.Prepare(Json("""{"model":"agent-small","messages":[{"role":"user","content":"hi"}],"tool_choice":"none"}""")).Mode == AgentMode.Passthrough,
                "F: tool_choice 'none' did not select passthrough mode");
            Check(h.Loop.Prepare(Json("""{"model":"agent-small","messages":[{"role":"user","content":"hi"}],"function_call":"none"}""")).Mode == AgentMode.Passthrough,
                "F: the legacy function_call 'none' did not select passthrough mode");

            // Client tools in the wrong shape are rejected instead of being read as "no client tools" (agent mode)
            foreach (var (field, value) in new[] { ("tools", "{}"), ("tools", "\"weather__get_weather\""), ("functions", """{"name":"f"}""") })
            {
                var malformed = h.Loop.Prepare(Json($$"""{"model":"agent-small","messages":[{"role":"user","content":"hi"}],"{{field}}":{{value}}}"""));
                Check(!malformed.IsValid && malformed.ErrorType == "invalid_request_error" && malformed.Error!.Contains($"'{field}'", StringComparison.Ordinal),
                    $"F: '{field}': {value} was accepted (mode {malformed.Mode}, error '{malformed.Error}')");
            }

            var nullTools = h.Loop.Prepare(Json("""{"model":"agent-small","messages":[{"role":"user","content":"hi"}],"tools":null}"""));
            Check(nullTools.IsValid && nullTools.Mode == AgentMode.Agent, $"F: 'tools': null was not treated as omitted ({nullTools.Error})");
            Check(h.Loop.Prepare(Json("""{"model":"agent-small","messages":[{"role":"user","content":"hi"}],"stream":true}""")).Stream,
                "F: stream flag not detected");

            var missingMessages = h.Loop.Prepare(Json("""{"model":"agent-small"}"""));
            Check(!missingMessages.IsValid && missingMessages.ErrorType == "invalid_request_error", "F: missing messages accepted");
            Check(!h.Loop.Prepare(Json("""{"model":"agent-small","messages":[{"content":"hi"}]}""")).IsValid, "F: message without role accepted");
            var unknown = h.Loop.Prepare(Json("""{"model":"gpt-9","messages":[{"role":"user","content":"hi"}]}"""));
            Check(!unknown.IsValid && unknown.ErrorType == "model_not_found", "F: unknown model not reported as model_not_found");

            // The default model applies only when 'model' is omitted, never in place of a supplied value that is not a name
            foreach (var value in new[] { "42", "\"\"", "\"  \"", "null", """{"id":"agent-small"}""" })
            {
                var badModel = h.Loop.Prepare(Json($$"""{"model":{{value}},"messages":[{"role":"user","content":"hi"}]}"""));
                Check(!badModel.IsValid && badModel.ErrorType == "invalid_request_error" && badModel.Error!.Contains("'model'", StringComparison.Ordinal),
                    $"F: 'model': {value} was accepted as model '{badModel.RequestedModel}' (error '{badModel.Error}')");
            }

            var multiple = h.Loop.Prepare(Json("""{"model":"agent-small","n":2,"messages":[{"role":"user","content":"hi"}]}"""));
            Check(!multiple.IsValid && multiple.ErrorType == "invalid_request_error" && multiple.Error!.Contains("'n'", StringComparison.Ordinal),
                "F: n=2 was accepted in agent mode, which returns a single completion");
            Check(!h.Loop.Prepare(Json("""{"model":"agent-small","n":"2","messages":[{"role":"user","content":"hi"}]}""")).IsValid,
                "F: non-numeric n was accepted in agent mode");
            Check(h.Loop.Prepare(Json("""{"model":"agent-small","n":1,"messages":[{"role":"user","content":"hi"}]}""")).IsValid,
                "F: n=1 was rejected");
            var multiplePassthrough = h.Loop.Prepare(Json("""{"model":"agent-small","n":2,"tool_choice":"none","messages":[{"role":"user","content":"hi"}]}"""));
            Check(multiplePassthrough.IsValid && multiplePassthrough.Mode == AgentMode.Passthrough, "F: n=2 was rejected in passthrough mode");
        }

        await using (var h = Harness.Create(o => { o.AllowUnlistedModels = true; o.DefaultModelId = null; }))
        {
            var unlisted = h.Loop.Prepare(Json("""{"model":"ollama/qwen3.6:35b","messages":[{"role":"user","content":"hi"}]}"""));
            Check(unlisted.IsValid && unlisted.InferenceModel == "ollama/qwen3.6:35b", "F: unlisted model not forwarded verbatim when allowed");
            Check(!h.Loop.Prepare(Json("""{"messages":[{"role":"user","content":"hi"}]}""")).IsValid, "F: missing model accepted without a default");
        }

        // --- G. Inference failure propagates ---------------------------------
        await using (var h = Harness.Create())
        {
            var request = Json("""{"model":"agent-small","messages":[{"role":"user","content":"hi"}]}""");
            try
            {
                await h.Loop.RunAsync(request, h.Loop.Prepare(request), ct);
                errors.Add("G: RunAsync succeeded without any inference response");
            }
            catch (InferenceException)
            {
                // expected
            }
        }

        // --- H. Helpers -------------------------------------------------------
        var conversation = (JsonArray)JsonNode.Parse("""
            [{"role":"user","content":"first question"},{"role":"assistant","content":"answer"},
             {"role":"user","content":"second question"},{"role":"tool","content":"x"},{"role":"user","content":"third question"}]
            """)!;
        Check(AgentLoop.ExtractQuery(conversation) == "second question\nthird question", $"H: query was '{AgentLoop.ExtractQuery(conversation)}'");
        Check(AgentLoop.TryParseArguments("", out var emptyArgs, out _) && emptyArgs.ValueKind == JsonValueKind.Object, "H: empty arguments not treated as {}");
        Check(!AgentLoop.TryParseArguments("[1]", out _, out var arrayError) && arrayError!.Contains("Array", StringComparison.Ordinal), "H: array arguments accepted");
        Check(AgentLoop.TryParseArguments("""{"a":1}""", out var objectArgs, out _) && objectArgs.GetProperty("a").GetInt32() == 1, "H: object arguments not parsed");

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Agent loop executes tools, enforces budgets, and resolves models correctly" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    private static JsonObject Json(string json) => (JsonObject)JsonNode.Parse(json)!;

    private sealed class Harness : IAsyncDisposable
    {
        public required AgentLoop Loop { get; init; }
        public required FakeChatInference Inference { get; init; }
        public required FakeToolSource Source { get; init; }
        public required ToolRegistry Registry { get; init; }

        public static Harness Create(Action<AgentOptions>? configure = null, IReadOnlyList<SourceTool>? tools = null)
        {
            var source = new FakeToolSource("weather",
                tools ??
                [
                    new SourceTool("get_weather", "Current weather for a city",
                        FakeToolSource.Schema("""{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}""")),
                    new SourceTool("get_forecast", "Weather forecast", default)
                ],
                call: (tool, args, _) => Task.FromResult(tool == "get_weather"
                    ? new SourceToolResult(false, $"Sunny in {args["city"].GetString()}")
                    : new SourceToolResult(false, "Rain expected")));

            var config = new ToolAgentConfig
            {
                Agent = new AgentOptions
                {
                    Models = [new AgentModelConfig { Id = "agent-small", InferenceModel = "ollama/gpt-oss:20b" }],
                    DefaultModelId = "agent-small",
                    EmbeddingBaseUrl = null,
                    MaxToolRounds = 4
                }
            };
            configure?.Invoke(config.Agent);

            var options = Options.Create(config);
            var registry = new ToolRegistry([source], config, NullLogger<ToolRegistry>.Instance, TimeProvider.System);
            var inference = new FakeChatInference();
            var selector = new ToolSelector(new FakeEmbeddingClient(_ => [1f], configured: false), options, NullLogger<ToolSelector>.Instance);

            return new Harness
            {
                Loop = new AgentLoop(inference, registry, selector, options, NullLogger<AgentLoop>.Instance),
                Inference = inference,
                Source = source,
                Registry = registry
            };
        }

        public ValueTask DisposeAsync() => Registry.DisposeAsync();
    }
}
