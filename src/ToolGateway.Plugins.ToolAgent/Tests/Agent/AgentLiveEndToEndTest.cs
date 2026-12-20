using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Agent;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.Tests.Agent;

/// <summary>
/// Runs the configured agent against the real inference endpoint and MCP servers: asks for the
/// current UTC time and verifies the model called the time tool and answered with the current year.
/// </summary>
/// <remarks>
/// Runs only while the plugin is ready and the agent enabled, and reports a skip otherwise, so it never lists
/// tools from MCP servers (which can launch processes) or calls inference when the endpoints would not. Requires
/// <c>Plugins:ToolAgent:Agent:Models</c>, a reachable inference endpoint, and an MCP server exposing
/// <c>get_current_time</c> (for example <c>mcp-server-time</c>); without models or that tool it reports a skip, as
/// <c>McpStdioRoundTripTest</c> does for a missing server, and with them a failed run fails the test. A server that
/// fails to list its tools is a failure too, since it may be the one that provides the time tool.
/// The model is offered the time tool and nothing else, so it cannot call any other configured tool, some of
/// which may change state.
/// </remarks>
public sealed class AgentLiveEndToEndTest : IPluginTest<ToolAgentPlugin>
{
    private readonly ToolAgentPlugin _plugin;
    private readonly IChatInference _inference;
    private readonly IEmbeddingClient _embeddings;
    private readonly ToolRegistry _registry;
    private readonly IOptions<ToolAgentConfig> _config;
    private readonly ILoggerFactory _loggerFactory;

    public AgentLiveEndToEndTest(
        ToolAgentPlugin plugin,
        IChatInference inference,
        IEmbeddingClient embeddings,
        ToolRegistry registry,
        IOptions<ToolAgentConfig> config,
        ILoggerFactory loggerFactory)
    {
        _plugin = plugin;
        _inference = inference;
        _embeddings = embeddings;
        _registry = registry;
        _config = config;
        _loggerFactory = loggerFactory;
    }

    public string TestName => "agent-live-end-to-end";
    public string Description => "Asks the configured model for the current UTC time and verifies it used the MCP time tool";
    public TestCategory Category => TestCategory.EndToEnd;
    public string PluginName => ToolAgentPlugin.PluginName;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var agent = _config.Value.Agent;

        // The same conditions the agent endpoints serve under; checked before anything is contacted.
        if (_plugin.Status != PluginStatus.Ready)
            return Skip(sw, $"the tool-agent plugin is {_plugin.Status}, not Ready");
        if (agent is not { Enabled: true })
            return Skip(sw, "the agent is disabled (Plugins:ToolAgent:Agent:Enabled is false)");

        // Prerequisites that are not configured are skips: /api/tests/run executes every category, and the default
        // configuration has no agent models. Once they are configured, an inference failure fails the test.
        if (agent.Models.Count == 0)
            return Skip(sw, "no agent models are configured (set Plugins:ToolAgent:Agent:Models and a reachable inference endpoint to run it)");

        var catalog = await _registry.GetCatalogAsync(false, ct);
        var timeTool = catalog.Tools.FirstOrDefault(t => t.OriginalName == "get_current_time");
        if (timeTool is null)
        {
            // The catalog leaves out the tools of a server that failed to list them, and that server may be the time
            // server: then the tool is missing because of a failure, not because it was never configured.
            var failed = catalog.Sources.Where(s => !s.Healthy).Select(s => s.Name).ToList();
            if (failed.Count > 0)
                return Fail(sw, $"get_current_time is not listed and these MCP servers failed to list their tools: {string.Join(", ", failed)}");
            return Skip(sw, "no MCP server exposes get_current_time (for example mcp-server-time)");
        }

        // The agent loop offers every tool of its registry when they fit the limit, so it gets a registry that holds
        // the time tool only; calls still run through the live registry and its MCP connection.
        await using var timeOnly = new ToolRegistry([new SingleToolSource(_registry, timeTool)], _config.Value,
            _loggerFactory.CreateLogger<ToolRegistry>(), TimeProvider.System);
        var loop = new AgentLoop(_inference, timeOnly,
            new ToolSelector(_embeddings, _config, _loggerFactory.CreateLogger<ToolSelector>()),
            _config, _loggerFactory.CreateLogger<AgentLoop>());

        // An empty DefaultModelId means no default, as the validator and the endpoints read it.
        var modelId = string.IsNullOrWhiteSpace(agent.DefaultModelId) ? agent.Models[0].Id : agent.DefaultModelId;
        var request = new JsonObject
        {
            ["model"] = modelId,
            ["tool_trace"] = true,
            ["messages"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["content"] = "What is the current date and time in UTC? Use a tool to find out, then answer in one sentence."
            })
        };

        var preparation = loop.Prepare(request);
        if (!preparation.IsValid)
            return Fail(sw, $"Request preparation failed: {preparation.Error}");

        try
        {
            // A run that crosses midnight on 31 December may legitimately report either year.
            var startYear = DateTime.UtcNow.Year.ToString(CultureInfo.InvariantCulture);
            var result = await loop.RunAsync(request, preparation, ct);
            var acceptedYears = new HashSet<string>(StringComparer.Ordinal)
            {
                startYear,
                DateTime.UtcNow.Year.ToString(CultureInfo.InvariantCulture)
            };
            var errors = new List<string>();

            if (!result.Trace.Any(t => t.Name == timeTool.Name && !t.IsError))
                errors.Add($"The model did not successfully call {timeTool.Name}; calls: [{string.Join(", ", result.Trace.Select(t => $"{t.Name}{(t.IsError ? "(error)" : "")}"))}]");
            if (string.IsNullOrWhiteSpace(result.Content))
                errors.Add("The final answer was empty");
            else if (!acceptedYears.Any(year => result.Content.Contains(year, StringComparison.Ordinal)))
                errors.Add($"The final answer does not mention the current year: '{result.Content}'");

            sw.Stop();
            var summary = $"model {modelId} ({preparation.InferenceModel}), {result.InferenceCalls} inference call(s), " +
                          $"{result.Trace.Count} tool call(s), selection {result.SelectionMethod}: {Snippet(result.Content)}";
            return new TestResult(errors.Count == 0, TestName, PluginName, Category,
                errors.Count == 0 ? summary : $"{errors.Count} check(s) failed — {summary}",
                sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
        }
        catch (InferenceException ex)
        {
            return Fail(sw, $"Inference failed: {ex.Message}");
        }
    }

    private TestResult Fail(Stopwatch sw, string message)
    {
        sw.Stop();
        return new TestResult(false, TestName, PluginName, Category, message, sw.Elapsed, null);
    }

    private TestResult Skip(Stopwatch sw, string reason)
    {
        sw.Stop();
        return new TestResult(true, TestName, PluginName, Category, $"Skipped: {reason}", sw.Elapsed, null);
    }

    private static string Snippet(string text) => text.Length <= 160 ? text : text[..160] + "…";

    /// <summary>
    /// A source that lists one tool of a registry and calls it through that registry, so a registry built over it
    /// exposes the tool under the same gateway name and nothing else.
    /// </summary>
    private sealed class SingleToolSource(ToolRegistry registry, ToolDescriptor tool) : IToolSource
    {
        public string Name => tool.Source;

        public Task<IReadOnlyList<SourceTool>> ListToolsAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SourceTool>>([new SourceTool(tool.OriginalName, tool.Description, tool.InputSchema)]);

        public async Task<SourceToolResult> CallToolAsync(
            string toolName, IReadOnlyDictionary<string, JsonElement> arguments, CancellationToken ct)
        {
            // The registry built over this source resolves only the listed name, so toolName is always this tool.
            var result = await registry.InvokeAsync(tool.Name, ToObject(arguments), ct);
            return new SourceToolResult(result.IsError, result.Content);
        }

        // The registry passed in owns the real source and its connection.
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private static JsonElement ToObject(IReadOnlyDictionary<string, JsonElement> arguments)
        {
            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                foreach (var (name, value) in arguments)
                {
                    writer.WritePropertyName(name);
                    value.WriteTo(writer);
                }

                writer.WriteEndObject();
            }

            using var document = JsonDocument.Parse(buffer.ToArray());
            return document.RootElement.Clone();
        }
    }
}
