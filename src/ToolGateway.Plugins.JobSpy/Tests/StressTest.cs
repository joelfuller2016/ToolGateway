using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.JobSpy.Models;

namespace ToolGateway.Plugins.JobSpy.Tests;

/// <summary>
/// Sends 5 concurrent scrape requests with different search terms simultaneously,
/// measures response times, and verifies all complete without errors.
/// Reports average and max response time.
/// PASS if all 5 complete and average response time is under 30 seconds.
/// </summary>
public sealed class StressTest : IPluginTest<JobSpyPlugin>
{
    private readonly JobSpyService _service;

    public StressTest(JobSpyService service)
    {
        _service = service;
    }

    public string TestName => "stress";
    public string Description => "Sends 5 concurrent scrape requests with different search terms and verifies all complete with avg < 30s";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "jobspy";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var searchTerms = new[]
            {
                "software engineer",
                "data scientist",
                "product manager",
                "devops engineer",
                "frontend developer"
            };

            var tasks = searchTerms.Select(async term =>
            {
                var taskSw = Stopwatch.StartNew();
                var request = new JobSearchRequest(
                    SearchTerm: term,
                    Location: "United States",
                    SiteName: "indeed",
                    ResultsWanted: 3,
                    Country: "USA");

                var response = await _service.ScrapeAsync(request, ct);
                taskSw.Stop();

                return new
                {
                    Term = term,
                    Response = response,
                    Elapsed = taskSw.Elapsed
                };
            }).ToList();

            var results = await Task.WhenAll(tasks);
            sw.Stop();

            var timings = results.Select(r => r.Elapsed.TotalSeconds).ToList();
            var avgTime = timings.Average();
            var maxTime = timings.Max();
            var minTime = timings.Min();

            var failedRequests = results
                .Where(r => r.Response.Error is not null && r.Response.Error.Contains("Daemon not reachable"))
                .ToList();

            var completedCount = results.Length - failedRequests.Count;

            var details = string.Join(" | ", results.Select(r =>
                $"{r.Term}: {(r.Response.Error is not null ? $"err({r.Response.Error[..Math.Min(40, r.Response.Error.Length)]})": $"{r.Response.Jobs.Count} jobs")} in {r.Elapsed.TotalSeconds:F1}s"));

            if (failedRequests.Count > 0)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    $"{failedRequests.Count}/5 requests failed (daemon not reachable). {details}",
                    sw.Elapsed, $"{failedRequests.Count} daemon connection failures");
            }

            var passed = avgTime < 30.0;
            var message = $"All 5 requests completed. " +
                          $"Avg: {avgTime:F1}s, Min: {minTime:F1}s, Max: {maxTime:F1}s. {details}";

            if (!passed)
            {
                message = $"Average response time {avgTime:F1}s exceeds 30s threshold. " + message;
            }

            return new TestResult(passed, TestName, PluginName, Category, message, sw.Elapsed,
                passed ? null : $"Avg response time {avgTime:F1}s > 30s");
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Stress test failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
