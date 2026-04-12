using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobOps.Tests;

/// <summary>
/// Calls the pipeline runs history endpoint and verifies a valid response.
/// </summary>
public sealed class PipelineRunsSmokeTest : IPluginTest<JobOpsPlugin>
{
    private readonly JobOpsService _service;

    public PipelineRunsSmokeTest(JobOpsService service)
    {
        _service = service;
    }

    public string TestName => "pipeline-runs-smoke";
    public string Description => "Calls GET /api/pipeline/runs and verifies a valid response";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "jobops";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var runs = await _service.GetPipelineRunsAsync(ct);
            sw.Stop();

            return new TestResult(true, TestName, PluginName, Category,
                $"Pipeline runs endpoint returned {runs.Count} run(s)", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Pipeline runs failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
