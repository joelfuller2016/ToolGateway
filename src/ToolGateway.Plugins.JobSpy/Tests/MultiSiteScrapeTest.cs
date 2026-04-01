using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.JobSpy.Models;

namespace ToolGateway.Plugins.JobSpy.Tests;

/// <summary>
/// Scrapes "software engineer" from at least 3 different sites and verifies each
/// returns results with non-empty Title, Company, and JobUrl fields.
/// PASS if at least 2 of 3 sites return valid results.
/// </summary>
public sealed class MultiSiteScrapeTest : IPluginTest<JobSpyPlugin>
{
    private readonly JobSpyService _service;

    public MultiSiteScrapeTest(JobSpyService service)
    {
        _service = service;
    }

    public string TestName => "multi-site-scrape";
    public string Description => "Scrapes 'software engineer' from indeed, linkedin, and google; passes if at least 2 of 3 return valid results";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "jobspy";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var sites = new[] { "indeed", "linkedin", "google" };
            var siteResults = new Dictionary<string, (bool Success, int Count, string Detail)>();

            foreach (var site in sites)
            {
                var request = new JobSearchRequest(
                    SearchTerm: "software engineer",
                    Location: "United States",
                    SiteName: site,
                    ResultsWanted: 5,
                    Country: "USA");

                var response = await _service.ScrapeAsync(request, ct);

                if (response.Error is not null)
                {
                    siteResults[site] = (false, 0, $"Error: {response.Error}");
                    continue;
                }

                var validJobs = response.Jobs.Where(j =>
                    !string.IsNullOrWhiteSpace(j.Title) &&
                    !string.IsNullOrWhiteSpace(j.Company) &&
                    !string.IsNullOrWhiteSpace(j.JobUrl)).ToList();

                siteResults[site] = (validJobs.Count > 0, validJobs.Count,
                    $"{validJobs.Count}/{response.Jobs.Count} jobs with Title+Company+JobUrl");
            }

            sw.Stop();

            var successCount = siteResults.Count(kvp => kvp.Value.Success);
            var details = string.Join(" | ",
                siteResults.Select(kvp => $"{kvp.Key}: {kvp.Value.Detail}"));

            var passed = successCount >= 2;
            var message = $"{successCount}/3 sites returned valid results. {details}";

            return new TestResult(passed, TestName, PluginName, Category, message, sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Multi-site scrape test failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
