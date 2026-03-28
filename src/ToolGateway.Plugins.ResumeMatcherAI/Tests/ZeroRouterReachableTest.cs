using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.ResumeMatcherAI.Tests;

/// <summary>
/// Integration test that verifies ZeroRouter is reachable via its /health endpoint.
/// </summary>
public sealed class ZeroRouterReachableTest : IPluginTest<ResumeMatcherPlugin>
{
    private readonly ResumeMatcherService _service;

    public ZeroRouterReachableTest(ResumeMatcherService service)
    {
        _service = service;
    }

    public string TestName => "zerorouter-reachable";
    public string Description => "Verifies that ZeroRouter responds to health checks";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "resume-matcher-ai";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var isAvailable = await _service.IsZeroRouterAvailableAsync(ct);
            sw.Stop();

            return new TestResult(
                isAvailable,
                TestName,
                PluginName,
                Category,
                isAvailable ? "ZeroRouter is reachable" : "ZeroRouter is not reachable",
                sw.Elapsed,
                null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"ZeroRouter health check failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
