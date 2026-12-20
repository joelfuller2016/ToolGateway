using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Agent;

namespace ToolGateway.Plugins.ToolAgent.Tests.Agent;

/// <summary>
/// Calls <see cref="OpenAiChatInference.SendAsync"/> (the passthrough path) against an upstream that sends its headers
/// and then stalls: the inference timeout must end a request that does not stream, and a streamed response must still
/// be returned at its headers for the caller to relay.
/// </summary>
public sealed class InferencePassthroughTimeoutTest : IPluginTest<ToolAgentPlugin>
{
    public string TestName => "agent-passthrough-timeout";
    public string Description => "Bounds a stalled non-streaming passthrough body by the inference timeout and returns streamed responses at their headers";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => ToolAgentPlugin.PluginName;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        // The upstream answers 200 at once and never sends the body. The timeout is below the validated minimum of 5
        // seconds to keep the test short; the client applies the value it is given.
        var inference = new OpenAiChatInference(
            new StubHttpClientFactory(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StalledStream()) }),
            Options.Create(new ToolAgentConfig { Agent = new AgentOptions { InferenceTimeoutSeconds = 1 } }));

        // 1. Not streaming: the timeout covers the body, so the call ends with a timeout error instead of waiting.
        using (var guard = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            guard.CancelAfter(TimeSpan.FromSeconds(6));
            var elapsed = Stopwatch.StartNew();
            try
            {
                using var response = await inference.SendAsync(Json("""{"model":"m","messages":[{"role":"user","content":"hi"}]}"""), guard.Token);
                using (response.RequestMessage)
                {
                    await response.Content.ReadAsStringAsync(guard.Token);
                }

                errors.Add("1: a stalled body was read to its end");
            }
            catch (InferenceException ex)
            {
                if (!ex.Message.Contains("timed out after 1 seconds", StringComparison.Ordinal))
                    errors.Add($"1: expected a timeout error, got '{ex.Message}'");
                else if (elapsed.Elapsed > TimeSpan.FromSeconds(5))
                    errors.Add($"1: the timeout took {elapsed.Elapsed.TotalSeconds:F1}s");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                errors.Add($"1: a stalled non-streaming body was still being read after {elapsed.Elapsed.TotalSeconds:F1}s; the inference timeout did not cover it");
            }
        }

        // 2. Streaming: the response comes back at its headers, before any of the body, for the caller to relay.
        using (var guard = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            guard.CancelAfter(TimeSpan.FromSeconds(6));
            try
            {
                using var streamed = await inference.SendAsync(Json("""{"model":"m","stream":true,"messages":[{"role":"user","content":"hi"}]}"""), guard.Token);
                using (streamed.RequestMessage)
                {
                    if (streamed.StatusCode != HttpStatusCode.OK)
                        errors.Add($"2: the streamed response had status {(int)streamed.StatusCode}");
                }
            }
            catch (Exception ex) when (ex is InferenceException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                errors.Add($"2: a streamed response was not returned at its headers: {ex.GetType().Name}: {ex.Message}");
            }
        }

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Non-streaming passthrough bodies are bounded by the inference timeout; streamed ones are relayed" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    private static JsonObject Json(string json) => (JsonObject)JsonNode.Parse(json)!;
}
