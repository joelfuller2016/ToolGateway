using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.RxResume.Tests;

public sealed class ResponseTimeBenchmarkTest : IPluginTest<RxResumePlugin>
{
    private readonly RxResumeService _service;

    public ResponseTimeBenchmarkTest(RxResumeService service) => _service = service;

    public string TestName => "response-time-benchmark";
    public string Description => "Benchmarks health (<2s) and auth providers (<3s) response times";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "rxresume";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var results = new List<string>();
        var allPassed = true;

        var healthSw = Stopwatch.StartNew();
        var health = await _service.GetHealthAsync(ct);
        healthSw.Stop();

        if (health is null)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category, "App not reachable", sw.Elapsed, null);
        }

        if (healthSw.ElapsedMilliseconds > 2000)
        {
            results.Add($"SLOW: /api/health took {healthSw.ElapsedMilliseconds}ms (limit: 2000ms)");
            allPassed = false;
        }
        else
        {
            results.Add($"OK: /api/health in {healthSw.ElapsedMilliseconds}ms");
        }

        var providersSw = Stopwatch.StartNew();
        var providers = await _service.ListAuthProvidersAsync(ct);
        providersSw.Stop();

        if (providersSw.ElapsedMilliseconds > 3000)
        {
            results.Add($"SLOW: /auth/providers took {providersSw.ElapsedMilliseconds}ms (limit: 3000ms)");
            allPassed = false;
        }
        else
        {
            results.Add($"OK: /auth/providers in {providersSw.ElapsedMilliseconds}ms");
        }

        sw.Stop();
        return new TestResult(allPassed, TestName, PluginName, Category,
            string.Join("; ", results), sw.Elapsed, allPassed ? null : "Threshold exceeded");
    }
}
