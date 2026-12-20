using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Agent;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.Tests.Agent;

/// <summary>
/// Runs <see cref="AgentLiveEndToEndTest"/> against in-memory tool sources and a scripted inference endpoint to check
/// its guards: it contacts neither the MCP servers nor the inference endpoint unless the plugin is ready and the agent
/// enabled, it skips when models or the time tool are not configured but fails when configured inference fails, and
/// the model it runs is offered the time tool and no other configured tool.
/// </summary>
public sealed class AgentLiveEndToEndGuardTest : IPluginTest<ToolAgentPlugin>
{
    public string TestName => "agent-live-end-to-end-guards";
    public string Description => "Checks that the live agent test skips unless the agent can serve and is configured, fails on configured inference errors, and offers only the time tool";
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

        // Models are configured in every case, so only the plugin status or the agent's Enabled flag can stop the run.
        var notServing = new (string Case, Func<Harness, Task> Setup)[]
        {
            ("plugin never initialized", _ => Task.CompletedTask),
            ("plugin initialization failed", h => h.Plugin.InitializeAsync(new ToolAgentConfig { ToolCallTimeoutSeconds = 0 }, ct)),
            ("agent disabled", h =>
            {
                h.Config.Agent.Enabled = false;
                return h.Plugin.InitializeAsync(h.Config, ct);
            })
        };

        foreach (var (name, setup) in notServing)
        {
            await using var h = Harness.Create();
            await setup(h);
            var result = await h.Test.RunAsync(ct);
            Check(result.Passed && result.Message?.StartsWith("Skipped: ", StringComparison.Ordinal) == true,
                $"{name} (plugin {h.Plugin.Status}): expected a skip, got passed={result.Passed}: {result.Message}");
            Check(h.Time.ListCount == 0 && h.Inference.Requests.Count == 0,
                $"{name}: the live test listed tools {h.Time.ListCount} time(s) and sent {h.Inference.Requests.Count} inference request(s)");
        }

        // Ready and enabled, but a prerequisite is not configured: a skip, as for an optional server that is missing.
        await using (var h = Harness.Create())
        {
            h.Config.Agent.Models = [];
            h.Config.Agent.DefaultModelId = null;
            await h.Plugin.InitializeAsync(h.Config, ct);
            var result = await h.Test.RunAsync(ct);
            Check(result.Passed && result.Message?.StartsWith("Skipped: no agent models", StringComparison.Ordinal) == true,
                $"no models: expected a skip, got passed={result.Passed}: {result.Message}");
            Check(h.Time.ListCount == 0 && h.Inference.Requests.Count == 0,
                $"no models: the live test listed tools {h.Time.ListCount} time(s) and sent {h.Inference.Requests.Count} inference request(s)");
        }

        await using (var h = Harness.Create(withTimeTool: false))
        {
            await h.Plugin.InitializeAsync(h.Config, ct);
            var result = await h.Test.RunAsync(ct);
            Check(result.Passed && result.Message?.StartsWith("Skipped: no MCP server exposes get_current_time", StringComparison.Ordinal) == true,
                $"no time tool: expected a skip, got passed={result.Passed}: {result.Message}");
            Check(h.Inference.Requests.Count == 0, $"no time tool: the live test sent {h.Inference.Requests.Count} inference request(s)");
        }

        // The time server is configured but fails to list its tools: a failure naming it, not a skip.
        await using (var h = Harness.Create())
        {
            h.Time.ListFailure = new InvalidOperationException("the time server exited");
            await h.Plugin.InitializeAsync(h.Config, ct);
            var result = await h.Test.RunAsync(ct);
            Check(!result.Passed && result.Message?.Contains("failed to list their tools: time", StringComparison.Ordinal) == true,
                $"failed listing: expected a failure naming the time server, got passed={result.Passed}: {result.Message}");
            Check(h.Inference.Requests.Count == 0, $"failed listing: the live test sent {h.Inference.Requests.Count} inference request(s)");
        }

        // Everything configured but inference fails: a failure, not a skip.
        await using (var h = Harness.Create())
        {
            await h.Plugin.InitializeAsync(h.Config, ct);
            var result = await h.Test.RunAsync(ct); // no scripted response: the inference call fails
            Check(!result.Passed && result.Message?.StartsWith("Inference failed", StringComparison.Ordinal) == true,
                $"failing inference: expected a failure, got passed={result.Passed}: {result.Message}");
        }

        // Ready and enabled, with a state-changing tool configured beside the time tool: the model is offered the time
        // tool only, so its request for the other tool is refused and never reaches that tool's source.
        await using (var h = Harness.Create())
        {
            await h.Plugin.InitializeAsync(h.Config, ct);
            h.Inference
                .Then(FakeChatInference.ToolCalls(("d1", "files__delete_file", """{"path":"notes.txt"}""")))
                .Then(FakeChatInference.ToolCalls(("t1", "time__get_current_time", """{"timezone":"UTC"}""")))
                .Then(FakeChatInference.Text($"It is {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC."));
            var result = await h.Test.RunAsync(ct);
            var offered = h.Inference.Requests
                .Select(r => string.Join(",", (r["tools"] as JsonArray ?? new JsonArray()).Select(t => AgentLoop.GetString(t?["function"]?["name"]))))
                .ToList();
            Check(result.Passed, $"time tool run did not pass: {result.Message} {result.ErrorDetail}");
            Check(offered.Count > 0 && offered.All(names => names == "time__get_current_time"),
                $"time tool run: tools offered per inference request were [{string.Join(" | ", offered)}]");
            Check(h.Files.Calls.Count == 0, $"time tool run: {h.Files.Calls.Count} call(s) reached files__delete_file, which the test must not offer");
            Check(h.Time.Calls.Count == 1, $"time tool run: expected one call to the time tool, got {h.Time.Calls.Count}");
        }

        // An empty DefaultModelId is no default: the test runs the first configured model.
        await using (var h = Harness.Create())
        {
            h.Config.Agent.DefaultModelId = "";
            await h.Plugin.InitializeAsync(h.Config, ct);
            h.Inference
                .Then(FakeChatInference.ToolCalls(("t1", "time__get_current_time", """{"timezone":"UTC"}""")))
                .Then(FakeChatInference.Text($"It is {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC."));
            var result = await h.Test.RunAsync(ct);
            Check(result.Passed && h.Inference.Requests.Count > 0 && AgentLoop.GetString(h.Inference.Requests[0]["model"]) == "ollama/gpt-oss:20b",
                $"empty default model: expected a passing run on the first model, got passed={result.Passed}: {result.Message} {result.ErrorDetail}");
        }

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "The live agent test contacts nothing unless the agent can serve, and offers only the time tool" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    private sealed class Harness : IAsyncDisposable
    {
        public required AgentLiveEndToEndTest Test { get; init; }
        public required ToolAgentPlugin Plugin { get; init; }
        public required ToolAgentConfig Config { get; init; }
        public required FakeChatInference Inference { get; init; }
        public required FakeToolSource Time { get; init; }
        public required FakeToolSource Files { get; init; }
        public required ToolRegistry Registry { get; init; }

        public static Harness Create(bool withTimeTool = true)
        {
            var time = new FakeToolSource("time",
                [
                    new SourceTool("get_current_time", "Get the current time in a timezone",
                        FakeToolSource.Schema("""{"type":"object","properties":{"timezone":{"type":"string"}},"required":["timezone"]}"""))
                ],
                call: (_, args, _) => Task.FromResult(new SourceToolResult(false,
                    $"{{\"timezone\":\"{args["timezone"].GetString()}\",\"datetime\":\"{DateTime.UtcNow:O}\"}}")));
            var files = new FakeToolSource("files",
                [
                    new SourceTool("delete_file", "Delete a file",
                        FakeToolSource.Schema("""{"type":"object","properties":{"path":{"type":"string"}},"required":["path"]}"""))
                ]);

            var config = new ToolAgentConfig
            {
                Agent = new AgentOptions
                {
                    Models = [new AgentModelConfig { Id = "agent-small", InferenceModel = "ollama/gpt-oss:20b" }],
                    DefaultModelId = "agent-small",
                    EmbeddingBaseUrl = null
                }
            };

            var options = Options.Create(config);
            var registry = new ToolRegistry(withTimeTool ? [time, files] : [files], config, NullLogger<ToolRegistry>.Instance, TimeProvider.System);
            var inference = new FakeChatInference();
            var plugin = new ToolAgentPlugin(NullLogger<ToolAgentPlugin>.Instance);

            return new Harness
            {
                Test = new AgentLiveEndToEndTest(plugin, inference, new FakeEmbeddingClient(_ => [1f], configured: false),
                    registry, options, NullLoggerFactory.Instance),
                Plugin = plugin,
                Config = config,
                Inference = inference,
                Time = time,
                Files = files,
                Registry = registry
            };
        }

        public ValueTask DisposeAsync() => Registry.DisposeAsync();
    }
}
