using System.Diagnostics;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.HealthChecks;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.Tests;

/// <summary>
/// Verifies the MCP health check answers within its own deadline while a server does not answer (far below the
/// tool-call timeout), names the servers that did not answer, and leaves the listing running so the next probe reads
/// the catalog instead of starting over.
/// </summary>
public sealed class McpHealthDeadlineTest : IPluginTest<ToolAgentPlugin>
{
    public string TestName => "mcp-health-deadline";
    public string Description => "Bounds the MCP health probe by HealthCheckTimeoutSeconds and names the servers that did not answer";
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

        // A tool-call timeout far beyond the probe's deadline, as with the 60s default.
        var config = new ToolAgentConfig { ToolCallTimeoutSeconds = 30, HealthCheckTimeoutSeconds = 1 };
        var plugin = new ToolAgentPlugin(NullLogger<ToolAgentPlugin>.Instance);
        await plugin.InitializeAsync(config, ct);
        Check(plugin.Status == PluginStatus.Ready, $"Plugin did not initialize: {plugin.Status}");

        var silentGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var silent = new FakeToolSource("silent", [new SourceTool("wait", null, default)]) { ListGate = silentGate.Task };
        var quick = new FakeToolSource("quick", [new SourceTool("ping", null, default)]);
        try
        {
            await using (var registry = new ToolRegistry([silent, quick], config, NullLogger<ToolRegistry>.Instance, TimeProvider.System))
            {
                var check = new McpServersHealthCheck(registry, plugin, Options.Create(config));

                var probe = Stopwatch.StartNew();
                var partial = await check.CheckHealthAsync(new HealthCheckContext(), ct);
                probe.Stop();
                Check(probe.Elapsed < TimeSpan.FromSeconds(3),
                    $"Health probe took {probe.Elapsed.TotalSeconds:0.0}s with a 1s deadline and a 30s tool-call timeout");
                Check(partial.Status == HealthStatus.Degraded &&
                      partial.Description?.Contains("not answering: silent", StringComparison.Ordinal) == true &&
                      partial.Description.Contains("1/2", StringComparison.Ordinal) &&
                      !partial.Description.Contains("quick", StringComparison.Ordinal),
                    $"Expected Degraded naming only 'silent', got {partial.Status}: {partial.Description}");

                // The probe stopped waiting without cancelling the listing: once the server answers, that same listing
                // publishes the catalog and the next probe reads it.
                silentGate.SetResult();
                await registry.GetCatalogAsync(false, ct);
                Check(silent.ListCount == 1, $"The probe's listing was abandoned and the server was listed {silent.ListCount} times");
                var healthy = await check.CheckHealthAsync(new HealthCheckContext(), ct);
                Check(healthy.Status == HealthStatus.Healthy, $"After the server answered, health was {healthy.Status}: {healthy.Description}");
            }

            // No server answers: Unhealthy, naming them.
            var muteGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var mute = new FakeToolSource("mute", []) { ListGate = muteGate.Task };
            await using (var registry = new ToolRegistry([mute], config, NullLogger<ToolRegistry>.Instance, TimeProvider.System))
            {
                var none = await new McpServersHealthCheck(registry, plugin, Options.Create(config)).CheckHealthAsync(new HealthCheckContext(), ct);
                Check(none.Status == HealthStatus.Unhealthy && none.Description?.Contains("not answering: mute", StringComparison.Ordinal) == true,
                    $"Expected Unhealthy naming 'mute', got {none.Status}: {none.Description}");
                muteGate.SetResult();
                await registry.GetCatalogAsync(false, ct);
            }

            // One server failed at once and the other is silent: none is available, so Unhealthy, naming both. A
            // failure is an answer, but not an available server.
            var hushGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var hush = new FakeToolSource("hush", []) { ListGate = hushGate.Task };
            var broken = new FakeToolSource("broken", [], listFailure: new InvalidOperationException("connection refused"));
            await using (var registry = new ToolRegistry([hush, broken], config, NullLogger<ToolRegistry>.Instance, TimeProvider.System))
            {
                var unavailable = await new McpServersHealthCheck(registry, plugin, Options.Create(config)).CheckHealthAsync(new HealthCheckContext(), ct);
                Check(unavailable.Status == HealthStatus.Unhealthy &&
                      unavailable.Description?.Contains("not answering: hush", StringComparison.Ordinal) == true &&
                      unavailable.Description.Contains("failed: broken", StringComparison.Ordinal),
                    $"With one server failed and one silent, expected Unhealthy naming both, got {unavailable.Status}: {unavailable.Description}");
                hushGate.SetResult();
                await registry.GetCatalogAsync(false, ct);
            }
        }
        finally
        {
            silentGate.TrySetResult();
        }

        Check(McpServersHealthCheck.NotReady(new ToolRegistry.ListingProgress([], [], []), TimeSpan.FromSeconds(1)).Status == HealthStatus.Degraded,
            "A catalog that was late with no server still listing or failed was not Degraded");

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "The MCP health probe keeps to its deadline and names servers that did not answer" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }
}
