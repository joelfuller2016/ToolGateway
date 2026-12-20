using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.Tests;

/// <summary>
/// Verifies sources cannot spend each other's time: resolving a tool consults only the source that owns it, so a
/// stalled unrelated source costs calls nothing, even with ToolListCacheSeconds 0.
/// </summary>
public sealed class ToolSourceIsolationTest : IPluginTest<ToolAgentPlugin>
{
    public string TestName => "tool-source-isolation";
    public string Description => "Keeps a stalled source from spending the time of calls to other sources";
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

        // --- A stalled source costs calls to other sources nothing, even with no caching -------------------
        var stalledGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stalled = new FakeToolSource("stalled", [new SourceTool("never", null, default)]) { ListGate = stalledGate.Task };
        var fast = new FakeToolSource("fast", [new SourceTool("ping", "Answers in 100ms", default)], call: async (_, _, token) =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), token);
            return new SourceToolResult(false, "pong");
        });
        try
        {
            await using var registry = new ToolRegistry([stalled, fast], new ToolAgentConfig { ToolCallTimeoutSeconds = 1, ToolListCacheSeconds = 0 },
                NullLogger<ToolRegistry>.Instance, TimeProvider.System);
            for (var call = 1; call <= 3; call++)
            {
                var wall = Stopwatch.StartNew();
                var result = await registry.InvokeAsync("fast__ping", Json("{}"), ct);
                wall.Stop();
                Check(!result.IsError && result.Content == "pong" && wall.Elapsed < TimeSpan.FromMilliseconds(800),
                    $"Call {call} to a healthy source returned '{result.Content}' after {wall.Elapsed.TotalMilliseconds:0}ms while another source was stalled");
            }

            Check(stalled.ListCount == 0, $"Calls to another source listed the stalled source {stalled.ListCount} time(s)");
            Check(fast.ListCount == 3, $"With ToolListCacheSeconds 0 each call should list its own source once; it was listed {fast.ListCount} time(s)");
        }
        finally
        {
            stalledGate.TrySetResult();
        }

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "A stalled source does not spend the time of calls to other sources" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
