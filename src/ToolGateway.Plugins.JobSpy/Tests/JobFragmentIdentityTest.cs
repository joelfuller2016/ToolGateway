using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.JobSpy.Models;

namespace ToolGateway.Plugins.JobSpy.Tests;

/// <summary>
/// Calls <see cref="JobDeduplicator"/> directly: a URL fragment that names a posting keeps two vacancies apart,
/// while an empty fragment or a text directive, which only scrolls the page, does not split one vacancy.
/// </summary>
public sealed class JobFragmentIdentityTest : IPluginTest<JobSpyPlugin>
{
    public string TestName => "job-dedup-fragments";
    public string Description => "Keeps hash-routed postings apart and ignores only fragments that name no posting";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "jobspy";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        void Check(bool ok, string error) { if (!ok) errors.Add(error); }

        Check(JobDeduplicator.Identity("https://ats.example/careers/#/posting/1") !=
              JobDeduplicator.Identity("https://ats.example/careers/#/posting/2"), "The identity dropped a fragment that names the posting");
        Check(JobDeduplicator.Identity("https://ats.example/careers/#/posting/1") ==
              JobDeduplicator.Identity("https://ats.example/careers/#/posting/1:~:text=Apply"), "A text directive split one posting");
        Check(JobDeduplicator.Identity("https://ats.example/jobs/7#") ==
              JobDeduplicator.Identity("https://ats.example/jobs/7"), "An empty fragment split one posting");

        // Two boards list different hash-routed postings of one employer site: both stay.
        var distinct = Apply(
            Job("indeed", "https://www.indeed.com/viewjob?jk=1", "https://ats.example/careers/#/posting/1"),
            Job("linkedin", "https://www.linkedin.com/jobs/view/222", "https://ats.example/careers/#/posting/2"));
        Check(distinct.Jobs.Count == 2 && distinct.DuplicatesRemoved == 0,
            $"Distinct hash-routed postings were merged ({distinct.Jobs.Count} left, {distinct.DuplicatesRemoved} removed)");

        // The same hash-routed posting from two boards still merges, text directive or not.
        var same = Apply(
            Job("indeed", "https://www.indeed.com/viewjob?jk=1", "https://ats.example/careers/#/posting/1"),
            Job("linkedin", "https://www.linkedin.com/jobs/view/222", "https://ats.example/careers/#/posting/1:~:text=Apply"));
        Check(same.Jobs.Count == 1 && same.DuplicatesRemoved == 1 && same.Jobs[0].Sources.Count == 2,
            $"One hash-routed posting listed by two boards was not merged ({same.Jobs.Count} left)");
        sw.Stop();

        return Task.FromResult(new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Fragments that name a posting keep vacancies apart; scroll-only fragments do not" : string.Join("; ", errors),
            sw.Elapsed, null));
    }

    private static JobSearchResponse Apply(params JobResult[] jobs)
    {
        var response = new JobSearchResponse { Jobs = [.. jobs], TotalResults = jobs.Length };
        JobDeduplicator.Apply(response);
        return response;
    }

    private static JobResult Job(string site, string url, string direct) =>
        new() { Title = "Engineer", SiteName = site, JobUrl = url, JobUrlDirect = direct };
}
