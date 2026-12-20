using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.Tests;

/// <summary>
/// Verifies a source's listing ends at its timeout even when the source ignores cancellation: the catalog (and a
/// forced refresh) still arrives on time with that source failed and the other sources published, and a listing that
/// finishes late does not make the source healthy.
/// </summary>
public sealed class ToolListingDeadlineTest : IPluginTest<ToolAgentPlugin>
{
    public string TestName => "tool-listing-deadline";
    public string Description => "Ends a listing at its timeout even when the source ignores cancellation, and publishes the other sources";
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

        var stuckGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stuck = new FakeToolSource("stuck", [new SourceTool("never", null, default)])
        {
            ListGate = stuckGate.Task,
            ListGateIgnoresCancellation = true
        };
        var quick = new FakeToolSource("quick", [new SourceTool("ping", null, default)]);

        // Released after 4s in any case, so a registry that waits on the source finishes (and fails the checks below)
        // instead of hanging the test.
        _ = Task.Delay(TimeSpan.FromSeconds(4), CancellationToken.None).ContinueWith(_ => stuckGate.TrySetResult(), TaskScheduler.Default);
        try
        {
            await using var registry = new ToolRegistry([stuck, quick], new ToolAgentConfig { ToolCallTimeoutSeconds = 1 },
                NullLogger<ToolRegistry>.Instance, TimeProvider.System);

            var wall = Stopwatch.StartNew();
            var catalog = await registry.GetCatalogAsync(false, ct);
            wall.Stop();
            Check(wall.Elapsed < TimeSpan.FromSeconds(1.8),
                $"A source that ignores its 1s listing timeout held the catalog for {wall.Elapsed.TotalSeconds:0.0}s");
            var stuckStatus = catalog.Sources.Single(s => s.Name == "stuck");
            Check(!stuckStatus.Healthy && stuckStatus.Error == ToolRegistry.ToolListingFailedMessage,
                $"The source that timed out was reported as {(stuckStatus.Healthy ? "healthy" : stuckStatus.Error)}");
            var names = catalog.Tools.Select(t => t.Name).ToList();
            Check(catalog.Sources.Single(s => s.Name == "quick").Healthy && names.SequenceEqual(["quick__ping"]),
                $"The other source was not published with the catalog: [{string.Join(", ", names)}]");

            var forcedWall = Stopwatch.StartNew();
            await registry.GetCatalogAsync(true, ct);
            forcedWall.Stop();
            Check(forcedWall.Elapsed < TimeSpan.FromSeconds(1.8) && stuck.ListCount == 2,
                $"A forced refresh took {forcedWall.Elapsed.TotalSeconds:0.0}s and listed the stuck source {stuck.ListCount} time(s)");

            // The abandoned listings now finish; finishing late does not make the source healthy.
            stuckGate.TrySetResult();
            await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
            var after = await registry.GetCatalogAsync(false, ct);
            Check(!after.Sources.Single(s => s.Name == "stuck").Healthy, "A listing that finished after its timeout was recorded as healthy");
        }
        finally
        {
            stuckGate.TrySetResult();
        }

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "A listing ends at its timeout even when the source ignores cancellation" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }
}
