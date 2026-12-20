using System.Diagnostics;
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
/// enabled.
/// </summary>
public sealed class AgentLiveEndToEndGuardTest : IPluginTest<ToolAgentPlugin>
{
    public string TestName => "agent-live-end-to-end-guards";
    public string Description => "Checks that the live agent test skips without listing tools or calling inference unless the plugin is ready and the agent enabled";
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

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "The live agent test contacts nothing unless the plugin is ready and the agent enabled" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    private sealed class Harness : IAsyncDisposable
    {
        public required AgentLiveEndToEndTest Test { get; init; }
        public required ToolAgentPlugin Plugin { get; init; }
        public required ToolAgentConfig Config { get; init; }
        public required FakeChatInference Inference { get; init; }
        public required FakeToolSource Time { get; init; }
        public required ToolRegistry Registry { get; init; }

        public static Harness Create()
        {
            var time = new FakeToolSource("time",
                [
                    new SourceTool("get_current_time", "Get the current time in a timezone",
                        FakeToolSource.Schema("""{"type":"object","properties":{"timezone":{"type":"string"}},"required":["timezone"]}"""))
                ],
                call: (_, args, _) => Task.FromResult(new SourceToolResult(false,
                    $"{{\"timezone\":\"{args["timezone"].GetString()}\",\"datetime\":\"{DateTime.UtcNow:O}\"}}")));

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
            var registry = new ToolRegistry([time], config, NullLogger<ToolRegistry>.Instance, TimeProvider.System);
            var inference = new FakeChatInference();
            var loop = new AgentLoop(inference, registry,
                new ToolSelector(new FakeEmbeddingClient(_ => [1f], configured: false), options, NullLogger<ToolSelector>.Instance),
                options, NullLogger<AgentLoop>.Instance);
            var plugin = new ToolAgentPlugin(NullLogger<ToolAgentPlugin>.Instance);

            return new Harness
            {
                Test = new AgentLiveEndToEndTest(plugin, loop, registry, options),
                Plugin = plugin,
                Config = config,
                Inference = inference,
                Time = time,
                Registry = registry
            };
        }

        public ValueTask DisposeAsync() => Registry.DisposeAsync();
    }
}
