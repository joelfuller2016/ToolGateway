using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobOps.Tests;

/// <summary>
/// Calls the extractor health endpoint and verifies extractors are reporting status.
/// </summary>
public sealed class ExtractorHealthSmokeTest : IPluginTest<JobOpsPlugin>
{
    private readonly JobOpsService _service;

    public ExtractorHealthSmokeTest(JobOpsService service)
    {
        _service = service;
    }

    public string TestName => "extractor-health-smoke";
    public string Description => "Calls GET /api/extractor-health and verifies extractors report status";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "jobops";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var health = await _service.GetExtractorHealthAsync(ct);
            sw.Stop();

            if (health is null)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    "Extractor health endpoint returned null (container may not be running)", sw.Elapsed, null);
            }

            return new TestResult(true, TestName, PluginName, Category,
                "Extractor health endpoint responded with status data", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Extractor health check failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
