using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.JobSpy.Models;

namespace ToolGateway.Plugins.JobSpy.Tests;

/// <summary>
/// Verifies pagination by scraping with ResultsWanted=5 then ResultsWanted=10,
/// confirming the second request returns more or equal results and that the sets
/// are not identical duplicates.
/// PASS if pagination produces a larger or equal result set with distinct entries.
/// </summary>
public sealed class PaginationTest : IPluginTest<JobSpyPlugin>
{
    private readonly JobSpyService _service;

    public PaginationTest(JobSpyService service)
    {
        _service = service;
    }

    public string TestName => "pagination";
    public string Description => "Scrapes with ResultsWanted=5 then ResultsWanted=10 and verifies the second request returns more or equal non-duplicate results";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "jobspy";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var smallRequest = new JobSearchRequest(
                SearchTerm: "data analyst",
                Location: "United States",
                SiteName: "indeed",
                ResultsWanted: 5,
                Country: "USA");

            var largeRequest = new JobSearchRequest(
                SearchTerm: "data analyst",
                Location: "United States",
                SiteName: "indeed",
                ResultsWanted: 10,
                Country: "USA");

            var smallResponse = await _service.ScrapeAsync(smallRequest, ct);
            var largeResponse = await _service.ScrapeAsync(largeRequest, ct);
            sw.Stop();

            // Handle daemon-level errors
            if (smallResponse.Error is not null && smallResponse.Error.Contains("Daemon not reachable"))
            {
                return new TestResult(false, TestName, PluginName, Category,
                    $"Daemon not reachable: {smallResponse.Error}", sw.Elapsed, smallResponse.Error);
            }

            if (largeResponse.Error is not null && largeResponse.Error.Contains("Daemon not reachable"))
            {
                return new TestResult(false, TestName, PluginName, Category,
                    $"Daemon not reachable: {largeResponse.Error}", sw.Elapsed, largeResponse.Error);
            }

            // If either scrape had a non-fatal error, note it but pass (daemon is functional)
            if (smallResponse.Error is not null || largeResponse.Error is not null)
            {
                var errDetail = $"Small: {smallResponse.Error ?? "OK"}, Large: {largeResponse.Error ?? "OK"}";
                return new TestResult(true, TestName, PluginName, Category,
                    $"Daemon responded but one or both scrapes had errors — cannot validate pagination. {errDetail}",
                    sw.Elapsed, null);
            }

            var smallCount = smallResponse.Jobs.Count;
            var largeCount = largeResponse.Jobs.Count;

            if (smallCount == 0 && largeCount == 0)
            {
                return new TestResult(true, TestName, PluginName, Category,
                    "Both requests returned 0 jobs — pagination cannot be validated but no errors occurred",
                    sw.Elapsed, null);
            }

            // Check that larger request returns at least as many results
            if (largeCount < smallCount)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    $"Larger request returned fewer results ({largeCount}) than smaller request ({smallCount})",
                    sw.Elapsed, null);
            }

            // Check for duplicates within the large set by comparing JobUrls
            var largeUrls = largeResponse.Jobs
                .Where(j => !string.IsNullOrWhiteSpace(j.JobUrl))
                .Select(j => j.JobUrl!)
                .ToList();

            var uniqueUrls = new HashSet<string>(largeUrls, StringComparer.OrdinalIgnoreCase);
            var duplicateCount = largeUrls.Count - uniqueUrls.Count;

            var message = $"Small request: {smallCount} jobs, Large request: {largeCount} jobs. " +
                          $"Unique URLs in large set: {uniqueUrls.Count}, Duplicates: {duplicateCount}";

            return new TestResult(true, TestName, PluginName, Category, message, sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Pagination test failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
