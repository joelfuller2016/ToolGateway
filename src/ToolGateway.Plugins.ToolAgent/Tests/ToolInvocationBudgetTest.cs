using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.Tests;

/// <summary>
/// Verifies the tool-call timeout covers the whole invocation: while an unrelated source blocks the catalog refresh,
/// a call ends within its budget, reports the time it spent, and never starts the tool once the budget is gone. Also
/// verifies that only an expired deadline is reported as a timeout: a source's own cancellation is a failed call, and
/// the caller's cancellation propagates.
/// </summary>
public sealed class ToolInvocationBudgetTest : IPluginTest<ToolAgentPlugin>
{
    public string TestName => "tool-invocation-budget";
    public string Description => "Counts resolution against the tool-call timeout, never starts a tool after it expires, and reports only its expiry as a timeout";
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

        // --- Resolution counts against the budget --------------------------------
        var stuckGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stuck = new FakeToolSource("stuck", []) { ListGate = stuckGate.Task, ListGateIgnoresCancellation = true };
        var started = 0;
        var worker = new FakeToolSource("worker", [new SourceTool("work", "Takes 400ms", default)], call: async (_, _, token) =>
        {
            Interlocked.Increment(ref started);
            await Task.Delay(TimeSpan.FromMilliseconds(400), token);
            return new SourceToolResult(false, "done");
        });

        try
        {
            await using var registry = new ToolRegistry([stuck, worker], new ToolAgentConfig { ToolCallTimeoutSeconds = 1 },
                NullLogger<ToolRegistry>.Instance, TimeProvider.System);

            // Released after 3s in any case, so a registry that waits for the catalog outside the budget finishes the
            // call (and fails the checks below) instead of hanging the test.
            _ = Task.Delay(TimeSpan.FromSeconds(3), CancellationToken.None).ContinueWith(_ => stuckGate.TrySetResult(), TaskScheduler.Default);

            var wall = Stopwatch.StartNew();
            var blocked = await registry.InvokeAsync("worker__work", Json("{}"), ct);
            wall.Stop();
            Check(blocked.IsError && blocked.Content.Contains("timed out", StringComparison.Ordinal),
                $"While another source blocked the catalog the call returned '{blocked.Content}' instead of timing out");
            Check(wall.Elapsed < TimeSpan.FromSeconds(1.6),
                $"A call with a 1s budget took {wall.Elapsed.TotalSeconds:0.00}s while another source blocked the catalog");
            Check(blocked.Duration >= TimeSpan.FromMilliseconds(900) && wall.Elapsed - blocked.Duration < TimeSpan.FromMilliseconds(250),
                $"Reported duration {blocked.Duration.TotalMilliseconds:0}ms does not cover the {wall.Elapsed.TotalMilliseconds:0}ms the call took");
            Check(Volatile.Read(ref started) == 0, "The tool was started after the invocation budget had expired");

            // Once the source answers, the same refresh publishes the catalog and calls run normally.
            stuckGate.TrySetResult();
            await registry.GetCatalogAsync(false, ct);
            var ok = await registry.InvokeAsync("worker__work", Json("{}"), ct);
            Check(!ok.IsError && ok.Content == "done" && ok.Duration < TimeSpan.FromSeconds(1),
                $"After the catalog was ready the call returned '{ok.Content}' in {ok.Duration.TotalMilliseconds:0}ms");
            Check(stuck.ListCount == 1, $"The blocked source was listed {stuck.ListCount} times; the abandoned wait restarted the refresh");
        }
        finally
        {
            stuckGate.TrySetResult();
        }

        // --- Only the expired deadline is a timeout ------------------------------
        var cancelling = new FakeToolSource("cancel",
        [
            new SourceTool("abort", "Cancels its own operation", default),
            new SourceTool("slow", "Takes 5s", default)
        ],
        call: async (tool, _, token) =>
        {
            if (tool == "abort")
                throw new OperationCanceledException("The source cancelled its own operation.");
            await Task.Delay(TimeSpan.FromSeconds(5), token);
            return new SourceToolResult(false, "late");
        });
        await using (var registry = new ToolRegistry([cancelling], new ToolAgentConfig { ToolCallTimeoutSeconds = 1 },
                         NullLogger<ToolRegistry>.Instance, TimeProvider.System))
        {
            var aborted = await registry.InvokeAsync("cancel__abort", Json("{}"), ct);
            Check(aborted.IsError && aborted.Content == ToolRegistry.ToolCallFailedMessage,
                $"A cancellation the source raised itself was reported as '{aborted.Content}' instead of a failed call");

            var expired = await registry.InvokeAsync("cancel__slow", Json("{}"), ct);
            Check(expired.IsError && expired.Content.Contains("timed out after 1 seconds", StringComparison.Ordinal),
                $"The expired deadline was reported as '{expired.Content}'");

            using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
            caller.CancelAfter(TimeSpan.FromMilliseconds(200));
            try
            {
                var result = await registry.InvokeAsync("cancel__slow", Json("{}"), caller.Token);
                errors.Add($"The caller's cancellation returned a result ('{result.Content}') instead of propagating");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // expected: the caller's own cancellation propagates
            }
        }

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "The tool-call timeout covers resolution and dispatch, and only its expiry is a timeout" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
