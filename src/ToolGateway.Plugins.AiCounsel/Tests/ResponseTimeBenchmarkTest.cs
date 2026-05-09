using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.AiCounsel.Tests;

/// <summary>
/// End-to-end benchmark that measures deliberation response time to ensure
/// it completes within acceptable bounds.
/// </summary>
public sealed class ResponseTimeBenchmarkTest : IPluginTest<AiCounselPlugin>
{
    private readonly AiCounselService _service;

    public ResponseTimeBenchmarkTest(AiCounselService service) => _service = service;

    public string TestName => "response-time-benchmark";
    public string Description => "Measures deliberation response time (target: < 60s for 1-round quick mode)";
    public TestCategory Category => TestCategory.EndToEnd;
    public string PluginName => "ai-counsel";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            if (!_service.IsInstalled() || !await _service.IsZeroRouterAvailableAsync(ct))
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "Prerequisites not met (install or ZeroRouter)", sw.Elapsed, null);
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(120));

            var result = await _service.DeliberateAsync(
                question: "Is Python or JavaScript better for scripting? One sentence answer.",
                mode: "quick",
                rounds: 1,
                participants: null,  // Use ZeroRouter defaults (2 participants)
                ct: cts.Token);

            sw.Stop();

            var seconds = sw.Elapsed.TotalSeconds;
            var passed = seconds < 60 && !string.IsNullOrWhiteSpace(result);

            return new TestResult(passed, TestName, PluginName, Category,
                $"Deliberation completed in {seconds:F1}s ({result.Length} bytes)" +
                (seconds >= 60 ? " — SLOW: exceeded 60s target" : ""),
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Benchmark failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
