using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobSpy.Tests;

/// <summary>
/// Verifies that the daemon /sites endpoint returns a non-empty list of supported sites.
/// </summary>
public sealed class SupportedSitesTest : IPluginTest<JobSpyPlugin>
{
    private readonly JobSpyService _service;

    public SupportedSitesTest(JobSpyService service)
    {
        _service = service;
    }

    public string TestName => "supported-sites";
    public string Description => "Verifies GET /sites returns a non-empty list of supported job sites";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "jobspy";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var sites = await _service.GetSupportedSitesAsync(ct);
            sw.Stop();

            if (sites.Count > 0)
            {
                return new TestResult(true, TestName, PluginName, Category,
                    $"Daemon reports {sites.Count} supported site(s): {string.Join(", ", sites)}",
                    sw.Elapsed, null);
            }

            return new TestResult(false, TestName, PluginName, Category,
                "No supported sites returned from daemon /sites endpoint", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Supported sites check failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
