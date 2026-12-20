using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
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
/// <c>get_current_time</c> (for example <c>mcp-server-time</c>). Fails with an explicit message otherwise.
/// </remarks>
public sealed class AgentLiveEndToEndTest : IPluginTest<ToolAgentPlugin>
{
    private readonly ToolAgentPlugin _plugin;
    private readonly AgentLoop _loop;
    private readonly ToolRegistry _registry;
    private readonly IOptions<ToolAgentConfig> _config;

    public AgentLiveEndToEndTest(ToolAgentPlugin plugin, AgentLoop loop, ToolRegistry registry, IOptions<ToolAgentConfig> config)
    {
        _plugin = plugin;
        _loop = loop;
        _registry = registry;
        _config = config;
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

        if (agent.Models.Count == 0)
            return Fail(sw, "Configure Plugins:ToolAgent:Agent:Models and a reachable inference endpoint to run this test");

        var catalog = await _registry.GetCatalogAsync(false, ct);
        var timeTool = catalog.Tools.FirstOrDefault(t => t.OriginalName == "get_current_time");
        if (timeTool is null)
            return Fail(sw, "Requires an MCP server exposing get_current_time (for example mcp-server-time)");

        var modelId = agent.DefaultModelId ?? agent.Models[0].Id;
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

        var preparation = _loop.Prepare(request);
        if (!preparation.IsValid)
            return Fail(sw, $"Request preparation failed: {preparation.Error}");

        try
        {
            // A run that crosses midnight on 31 December may legitimately report either year.
            var startYear = DateTime.UtcNow.Year.ToString(CultureInfo.InvariantCulture);
            var result = await _loop.RunAsync(request, preparation, ct);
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
}
