using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.AiCounsel.Tests;

/// <summary>
/// Integration test that verifies ZeroRouter is reachable (required for all deliberation models).
/// </summary>
public sealed class ZeroRouterReachableTest : IPluginTest<AiCounselPlugin>
{
    private readonly AiCounselService _service;

    public ZeroRouterReachableTest(AiCounselService service) => _service = service;

    public string TestName => "zerorouter-reachable";
    public string Description => "Verifies ZeroRouter responds to health checks";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "ai-counsel";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var available = await _service.IsZeroRouterAvailableAsync(ct);
            sw.Stop();

            return new TestResult(
                available, TestName, PluginName, Category,
                available ? "ZeroRouter is reachable" : "ZeroRouter is not reachable at configured URL",
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"ZeroRouter health check failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
