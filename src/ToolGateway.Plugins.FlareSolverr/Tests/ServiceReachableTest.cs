using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.FlareSolverr.Tests;

/// <summary>
/// Integration test that verifies the FlareSolverr service is reachable.
/// </summary>
public sealed class ServiceReachableTest : IPluginTest<FlareSolverrPlugin>
{
    private readonly FlareSolverrService _service;

    public ServiceReachableTest(FlareSolverrService service)
    {
        _service = service;
    }

    public string TestName => "service-reachable";
    public string Description => "Verifies that the FlareSolverr service responds to health checks";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "flaresolverr";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var (isRunning, version, error) = await _service.GetStatusAsync(ct);
        sw.Stop();

        return new TestResult(
            isRunning,
            TestName,
            PluginName,
            Category,
            isRunning ? $"FlareSolverr v{version} is running" : $"Not reachable: {error}",
            sw.Elapsed,
            null);
    }
}
