using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobOps.Tests;

/// <summary>
/// Calls the jobs list endpoint and verifies a valid response is returned.
/// </summary>
public sealed class JobsListSmokeTest : IPluginTest<JobOpsPlugin>
{
    private readonly JobOpsService _service;

    public JobsListSmokeTest(JobOpsService service)
    {
        _service = service;
    }

    public string TestName => "jobs-list-smoke";
    public string Description => "Calls GET /api/jobs and verifies a valid paginated response";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "jobops";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var result = await _service.GetJobsAsync(limit: 5, ct: ct);
            sw.Stop();

            return new TestResult(true, TestName, PluginName, Category,
                $"Jobs endpoint returned {result.Jobs.Count} jobs (total: {result.Total})", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Jobs list failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
