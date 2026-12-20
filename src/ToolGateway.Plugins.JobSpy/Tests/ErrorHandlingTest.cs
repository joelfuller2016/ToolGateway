using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.JobSpy.Models;

namespace ToolGateway.Plugins.JobSpy.Tests;

/// <summary>
/// Validates that the scrape endpoint handles invalid or edge-case inputs gracefully
/// without throwing unhandled exceptions.
/// Tests: empty SearchTerm, invalid SiteName, and ResultsWanted=0.
/// PASS if all error cases are handled without exceptions.
/// </summary>
public sealed class ErrorHandlingTest : IPluginTest<JobSpyPlugin>
{
    private readonly JobSpyService _service;

    public ErrorHandlingTest(JobSpyService service)
    {
        _service = service;
    }

    public string TestName => "error-handling";
    public string Description => "Sends invalid inputs (empty search, bad site, zero results) and verifies graceful handling without unhandled exceptions";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "jobspy";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var results = new List<string>();
        var failures = new List<string>();

        // Case 1: Empty SearchTerm
        try
        {
            var emptySearch = new JobSearchRequest(
                SearchTerm: "",
                Location: "United States",
                SiteName: "indeed",
                ResultsWanted: 3,
                Country: "USA");

            var response = await _service.ScrapeAsync(emptySearch, ct);
            // Either an error message or empty results is acceptable — no crash
            if (response.Error is not null)
                results.Add($"Empty SearchTerm: returned error '{response.Error}' (OK)");
            else
                results.Add($"Empty SearchTerm: returned {response.Jobs.Count} jobs (OK)");
        }
        catch (Exception ex)
        {
            failures.Add($"Empty SearchTerm threw {ex.GetType().Name}: {ex.Message}");
        }

        // Case 2: Invalid SiteName
        try
        {
            var badSite = new JobSearchRequest(
                SearchTerm: "software engineer",
                Location: "United States",
                SiteName: "not_a_real_site_xyz",
                ResultsWanted: 3,
                Country: "USA");

            var response = await _service.ScrapeAsync(badSite, ct);
            if (response.Error is not null)
                results.Add($"Invalid SiteName: returned error '{response.Error}' (OK)");
            else
                results.Add($"Invalid SiteName: returned {response.Jobs.Count} jobs (OK)");
        }
        catch (Exception ex)
        {
            failures.Add($"Invalid SiteName threw {ex.GetType().Name}: {ex.Message}");
        }

        // Case 3: ResultsWanted = 0
        try
        {
            var zeroResults = new JobSearchRequest(
                SearchTerm: "software engineer",
                Location: "United States",
                SiteName: "indeed",
                ResultsWanted: 0,
                Country: "USA");

            var response = await _service.ScrapeAsync(zeroResults, ct);
            if (response.Error is not null)
                results.Add($"ResultsWanted=0: returned error '{response.Error}' (OK)");
            else
                results.Add($"ResultsWanted=0: returned {response.Jobs.Count} jobs (OK)");
        }
        catch (Exception ex)
        {
            failures.Add($"ResultsWanted=0 threw {ex.GetType().Name}: {ex.Message}");
        }

        sw.Stop();

        if (failures.Count > 0)
        {
            return new TestResult(false, TestName, PluginName, Category,
                $"{failures.Count}/3 error cases threw exceptions: {string.Join("; ", failures)}. " +
                $"Handled cases: {string.Join("; ", results)}",
                sw.Elapsed, string.Join("; ", failures));
        }

        return new TestResult(true, TestName, PluginName, Category,
            $"All 3 error cases handled gracefully. {string.Join("; ", results)}",
            sw.Elapsed, null);
    }
}
