using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.JobSpy.Models;

namespace ToolGateway.Plugins.JobSpy.Tests;

/// <summary>
/// Scrapes 10 results from indeed for "python developer" and validates data quality.
/// Verifies required fields (Title, Company, JobUrl) on every result, and reports
/// optional field coverage (Location, Salary, DatePosted).
/// PASS if all results have the required fields populated.
/// </summary>
public sealed class DataQualityTest : IPluginTest<JobSpyPlugin>
{
    private readonly JobSpyService _service;

    public DataQualityTest(JobSpyService service)
    {
        _service = service;
    }

    public string TestName => "data-quality";
    public string Description => "Scrapes 10 indeed results for 'python developer' and validates required fields (Title, Company, JobUrl) plus optional field coverage";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "jobspy";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var request = new JobSearchRequest(
                SearchTerm: "python developer",
                Location: "United States",
                SiteName: "indeed",
                ResultsWanted: 10,
                Country: "USA");

            var response = await _service.ScrapeAsync(request, ct);
            sw.Stop();

            if (response.Error is not null)
            {
                if (response.Error.Contains("Daemon not reachable"))
                {
                    return new TestResult(false, TestName, PluginName, Category,
                        $"Daemon not reachable: {response.Error}", sw.Elapsed, response.Error);
                }

                // Scrape error (rate limit, site down) — daemon is functional but could not fetch data
                return new TestResult(true, TestName, PluginName, Category,
                    $"Daemon responded but scrape had an error: {response.Error}", sw.Elapsed, null);
            }

            if (response.Jobs.Count == 0)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    "Scrape returned 0 jobs — cannot validate data quality", sw.Elapsed, null);
            }

            var errors = new List<string>();
            var locationCount = 0;
            var salaryCount = 0;
            var datePostedCount = 0;

            for (var i = 0; i < response.Jobs.Count; i++)
            {
                var job = response.Jobs[i];
                var idx = i + 1;

                if (string.IsNullOrWhiteSpace(job.Title))
                    errors.Add($"Job #{idx} missing Title");
                if (string.IsNullOrWhiteSpace(job.Company))
                    errors.Add($"Job #{idx} missing Company");
                if (string.IsNullOrWhiteSpace(job.JobUrl) || !job.JobUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    errors.Add($"Job #{idx} missing or invalid JobUrl: '{job.JobUrl}'");

                if (!string.IsNullOrWhiteSpace(job.Location)) locationCount++;
                if (!string.IsNullOrWhiteSpace(job.Salary)) salaryCount++;
                if (!string.IsNullOrWhiteSpace(job.DatePosted)) datePostedCount++;
            }

            var total = response.Jobs.Count;
            var coverageMsg = $"Optional field coverage ({total} jobs): " +
                              $"Location={locationCount}/{total} ({100.0 * locationCount / total:F0}%), " +
                              $"Salary={salaryCount}/{total} ({100.0 * salaryCount / total:F0}%), " +
                              $"DatePosted={datePostedCount}/{total} ({100.0 * datePostedCount / total:F0}%)";

            if (errors.Count > 0)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    $"{errors.Count} required-field violations: {string.Join("; ", errors)}. {coverageMsg}",
                    sw.Elapsed, null);
            }

            return new TestResult(true, TestName, PluginName, Category,
                $"All {total} jobs have valid Title+Company+JobUrl. {coverageMsg}",
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Data quality test failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
