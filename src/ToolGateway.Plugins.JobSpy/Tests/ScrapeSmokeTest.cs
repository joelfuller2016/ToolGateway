using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.JobSpy.Models;

namespace ToolGateway.Plugins.JobSpy.Tests;

/// <summary>
/// Performs a minimal scrape request and verifies the daemon returns data.
/// </summary>
public sealed class ScrapeSmokeTest : IPluginTest<JobSpyPlugin>
{
    private readonly JobSpyService _service;

    public ScrapeSmokeTest(JobSpyService service)
    {
        _service = service;
    }

    public string TestName => "scrape-smoke";
    public string Description => "Sends a minimal scrape request and verifies the daemon returns a response with jobs or a meaningful error";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "jobspy";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var request = new JobSearchRequest(
                SearchTerm: "software engineer",
                Location: "United States",
                SiteName: "indeed",
                ResultsWanted: 3,
                Country: "USA");

            var response = await _service.ScrapeAsync(request, ct);
            sw.Stop();

            if (response.Error is not null)
            {
                // A daemon-level error is still "working" if the daemon responded
                if (response.Error.Contains("Daemon not reachable"))
                {
                    return new TestResult(false, TestName, PluginName, Category,
                        $"Daemon not reachable: {response.Error}", sw.Elapsed, response.Error);
                }

                // Scrape errors (rate limit, site down) still mean the daemon is functional
                return new TestResult(true, TestName, PluginName, Category,
                    $"Daemon responded but scrape had an error: {response.Error} (elapsed {response.ElapsedSeconds:F1}s)",
                    sw.Elapsed, null);
            }

            return new TestResult(true, TestName, PluginName, Category,
                $"Scrape returned {response.TotalResults} job(s) in {response.ElapsedSeconds:F1}s",
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Scrape smoke test failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
