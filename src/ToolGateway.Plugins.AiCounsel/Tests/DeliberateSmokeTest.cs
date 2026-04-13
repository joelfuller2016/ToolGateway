using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.AiCounsel.Tests;

/// <summary>
/// Integration smoke test that runs a minimal 1-round deliberation with a single model
/// to verify the full pipeline works (Python process, ZeroRouter, model response).
/// </summary>
public sealed class DeliberateSmokeTest : IPluginTest<AiCounselPlugin>
{
    private readonly AiCounselService _service;

    public DeliberateSmokeTest(AiCounselService service) => _service = service;

    public string TestName => "deliberate-smoke";
    public string Description => "Runs a minimal 1-round deliberation to verify the full pipeline";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "ai-counsel";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            // Pre-flight: check dependencies
            if (!_service.IsInstalled())
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "ai-counsel not installed — skipping deliberation test",
                    sw.Elapsed, null);
            }

            if (!await _service.IsZeroRouterAvailableAsync(ct))
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "ZeroRouter not available — cannot run deliberation",
                    sw.Elapsed, null);
            }

            // Run a minimal deliberation with ZeroRouter defaults
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(120));

            var result = await _service.DeliberateAsync(
                question: "Should log levels default to INFO or DEBUG in production? Answer in one sentence.",
                mode: "quick",
                rounds: 1,
                participants: null,  // Uses ZeroRouter auto defaults
                ct: cts.Token);

            sw.Stop();

            if (string.IsNullOrWhiteSpace(result))
            {
                return new TestResult(false, TestName, PluginName, Category,
                    "Deliberation returned empty output", sw.Elapsed, null);
            }

            return new TestResult(true, TestName, PluginName, Category,
                $"Deliberation completed: {result.Length} bytes output in {sw.Elapsed.TotalSeconds:F1}s",
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Deliberation smoke test failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
