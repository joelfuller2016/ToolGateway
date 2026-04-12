using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobOps.Tests;

/// <summary>
/// Benchmarks response time for the health and jobs endpoints.
/// Fails if health takes >2s or jobs list takes >5s.
/// </summary>
public sealed class ResponseTimeBenchmarkTest : IPluginTest<JobOpsPlugin>
{
    private readonly JobOpsService _service;
    private readonly JobOpsConfig _config;

    public ResponseTimeBenchmarkTest(JobOpsService service, IOptions<JobOpsConfig> config)
    {
        _service = service;
        _config = config.Value;
    }

    public string TestName => "response-time-benchmark";
    public string Description => "Benchmarks health (<2s) and jobs list (<5s) response times";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "jobops";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var results = new List<string>();
        var allPassed = true;

        // Health benchmark
        var healthSw = Stopwatch.StartNew();
        var health = await _service.GetHealthAsync(ct);
        healthSw.Stop();

        if (health is null)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                "Container not reachable — cannot benchmark", sw.Elapsed, null);
        }

        if (healthSw.ElapsedMilliseconds > 2000)
        {
            results.Add($"SLOW: /health took {healthSw.ElapsedMilliseconds}ms (limit: 2000ms)");
            allPassed = false;
        }
        else
        {
            results.Add($"OK: /health in {healthSw.ElapsedMilliseconds}ms");
        }

        // Jobs list benchmark
        var jobsSw = Stopwatch.StartNew();
        var jobs = await _service.GetJobsAsync(limit: 10, ct: ct);
        jobsSw.Stop();

        if (jobsSw.ElapsedMilliseconds > 5000)
        {
            results.Add($"SLOW: /api/jobs took {jobsSw.ElapsedMilliseconds}ms (limit: 5000ms)");
            allPassed = false;
        }
        else
        {
            results.Add($"OK: /api/jobs in {jobsSw.ElapsedMilliseconds}ms ({jobs.Total} total)");
        }

        sw.Stop();
        return new TestResult(allPassed, TestName, PluginName, Category,
            string.Join("; ", results), sw.Elapsed, allPassed ? null : "Response time exceeded threshold");
    }
}
