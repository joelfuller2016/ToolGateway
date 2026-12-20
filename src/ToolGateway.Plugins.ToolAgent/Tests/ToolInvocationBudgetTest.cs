using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.Tests;

/// <summary>
/// Verifies the tool-call timeout covers the whole invocation: time spent waiting for the catalog counts against it,
/// the call ends within its budget (even when the source ignores cancellation) and reports the time it spent, and no
/// tool is started for a caller that has already cancelled. Also verifies that only an expired deadline is reported
/// as a timeout: a source's own cancellation is a failed call, and the caller's cancellation propagates.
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
        // Listing the catalog takes 600ms and the tool 600ms: together more than the 1s budget, each well within it.
        var started = 0;
        var worker = new FakeToolSource("worker", [new SourceTool("work", "Takes 600ms", default)], call: async (_, _, token) =>
        {
            Interlocked.Increment(ref started);
            await Task.Delay(TimeSpan.FromMilliseconds(600), token);
            return new SourceToolResult(false, "done");
        });
        await using (var registry = new ToolRegistry([worker], new ToolAgentConfig { ToolCallTimeoutSeconds = 1 },
                         NullLogger<ToolRegistry>.Instance, TimeProvider.System))
        {
            worker.ListGate = Task.Delay(TimeSpan.FromMilliseconds(600), ct);
            var wall = Stopwatch.StartNew();
            var slow = await registry.InvokeAsync("worker__work", Json("{}"), ct);
            wall.Stop();
            worker.ListGate = null;
            Check(slow.IsError && slow.Content.Contains("timed out", StringComparison.Ordinal),
                $"A 600ms listing plus a 600ms call with a 1s budget returned '{slow.Content}' instead of timing out");
            Check(wall.Elapsed < TimeSpan.FromSeconds(1.5),
                $"A call with a 1s budget took {wall.Elapsed.TotalSeconds:0.00}s, its catalog wait included");
            Check(slow.Duration >= TimeSpan.FromMilliseconds(900) && wall.Elapsed - slow.Duration < TimeSpan.FromMilliseconds(250),
                $"Reported duration {slow.Duration.TotalMilliseconds:0}ms does not cover the {wall.Elapsed.TotalMilliseconds:0}ms the call took");

            // With the catalog cached, the same call fits the budget.
            var ok = await registry.InvokeAsync("worker__work", Json("{}"), ct);
            Check(!ok.IsError && ok.Content == "done" && ok.Duration < TimeSpan.FromSeconds(1),
                $"With the catalog cached the call returned '{ok.Content}' in {ok.Duration.TotalMilliseconds:0}ms");

            // A caller that has already cancelled never starts the tool.
            var startedBefore = Volatile.Read(ref started);
            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();
            try
            {
                var result = await registry.InvokeAsync("worker__work", Json("{}"), cancelled.Token);
                errors.Add($"A cancelled caller got a result ('{result.Content}') instead of its cancellation");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // expected
            }

            Check(Volatile.Read(ref started) == startedBefore, "A tool was started for a caller that had already cancelled");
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

        // --- A source that ignores the deadline cannot hold the call --------------
        var deaf = new FakeToolSource("deaf", [new SourceTool("late", "Ignores cancellation and answers after 3s", default)],
            call: async (_, _, _) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(3), CancellationToken.None);
                return new SourceToolResult(false, "late answer");
            });
        await using (var registry = new ToolRegistry([deaf], new ToolAgentConfig { ToolCallTimeoutSeconds = 1 },
                         NullLogger<ToolRegistry>.Instance, TimeProvider.System))
        {
            await registry.GetCatalogAsync(false, ct);
            var wall = Stopwatch.StartNew();
            var late = await registry.InvokeAsync("deaf__late", Json("{}"), ct);
            wall.Stop();
            Check(late.IsError && late.Content.Contains("timed out after 1 seconds", StringComparison.Ordinal) &&
                  wall.Elapsed < TimeSpan.FromSeconds(1.6),
                $"A source that ignores the deadline returned '{late.Content}' after {wall.Elapsed.TotalSeconds:0.0}s with a 1s budget");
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
