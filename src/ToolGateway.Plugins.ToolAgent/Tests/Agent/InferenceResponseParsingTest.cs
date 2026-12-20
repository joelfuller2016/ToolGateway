using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Agent;

namespace ToolGateway.Plugins.ToolAgent.Tests.Agent;

/// <summary>
/// Gives the inference and embedding clients upstream responses with duplicate properties. Each must fail as an
/// <see cref="InferenceException"/>, which the agent reports as an upstream error (and tool selection answers with
/// its keyword fallback), never as an exception the endpoints do not handle.
/// </summary>
public sealed class InferenceResponseParsingTest : IPluginTest<ToolAgentPlugin>
{
    public string TestName => "agent-inference-response-parsing";
    public string Description => "Rejects upstream chat and embedding responses with duplicate properties as inference errors";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => ToolAgentPlugin.PluginName;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        foreach (var body in new[]
                 {
                     """{"id":"x","choices":[{"index":0,"message":{"role":"assistant","content":"a"},"finish_reason":"stop"}],"choices":[]}""",
                     """{"id":"x","choices":[{"index":0,"message":{"role":"assistant","content":"a","content":"b"},"finish_reason":"stop"}]}"""
                 })
        {
            var inference = new OpenAiChatInference(Upstream(body), Options.Create(new ToolAgentConfig()));
            var outcome = await OutcomeAsync(() => inference.CompleteAsync(
                (JsonObject)JsonNode.Parse("""{"model":"m","messages":[{"role":"user","content":"hi"}]}""")!, ct), ct);
            if (outcome is not InferenceException)
                errors.Add($"chat: {body} gave {Describe(outcome)} instead of an InferenceException");
        }

        var embeddings = new OllamaEmbeddingClient(Upstream("""{"embeddings":[[1,0]],"embeddings":[[0,1]]}"""), Options.Create(new ToolAgentConfig()));
        var embedOutcome = await OutcomeAsync(() => embeddings.EmbedAsync(["one"], ct), ct);
        if (embedOutcome is not InferenceException)
            errors.Add($"embeddings: a duplicate 'embeddings' property gave {Describe(embedOutcome)} instead of an InferenceException");

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Upstream responses with duplicate properties are inference errors" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    // The upstream answers every request with this body; nothing is sent over the network.
    private static StubHttpClientFactory Upstream(string body) =>
        new(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

    private static async Task<Exception?> OutcomeAsync(Func<Task> action, CancellationToken ct)
    {
        try
        {
            await action();
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return ex;
        }
    }

    private static string Describe(Exception? outcome) =>
        outcome is null ? "a parsed response" : $"{outcome.GetType().Name} ({outcome.Message})";
}
