using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.JobSpy.Models;

namespace ToolGateway.Plugins.JobSpy.Tests;

/// <summary>
/// Calls <see cref="JobDeduplicator"/> directly: an employer homepage or a landing page that a board gives for
/// several postings is not evidence that listings are one vacancy, while a posting-specific direct URL still merges
/// the same vacancy listed by two boards.
/// </summary>
public sealed class JobLandingPageTest : IPluginTest<JobSpyPlugin>
{
    public string TestName => "job-dedup-landing-pages";
    public string Description => "Keeps vacancies apart when their only shared link is a homepage or a shared landing page";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "jobspy";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        void Check(bool ok, string error) { if (!ok) errors.Add(error); }

        Check(JobDeduplicator.Identity("https://company.example/") is null &&
              JobDeduplicator.Identity("https://company.example/?utm_source=board") is null, "A site root counted as a posting identity");
        Check(JobDeduplicator.Identity("https://company.example/?id=5") is not null &&
              JobDeduplicator.Identity("https://company.example/#/job/5") is not null, "A root URL naming a posting lost its identity");

        // Driver and Cook: different Indeed postings whose direct link is the employer homepage.
        var homepage = Apply(
            Job("Driver", "indeed", "https://www.indeed.com/viewjob?jk=driver", "https://company.example/"),
            Job("Cook", "indeed", "https://www.indeed.com/viewjob?jk=cook", "https://company.example/"));
        Check(Titles(homepage) == "Driver, Cook" && homepage.DuplicatesRemoved == 0, $"Same-board homepage merge left: {Titles(homepage)}");

        // The homepage is no evidence across boards either.
        var acrossBoards = Apply(
            Job("Driver", "indeed", "https://www.indeed.com/viewjob?jk=driver", "https://company.example"),
            Job("Cook", "linkedin", "https://www.linkedin.com/jobs/view/777", "https://company.example"));
        Check(Titles(acrossBoards) == "Driver, Cook", $"Cross-board homepage merge left: {Titles(acrossBoards)}");

        // A careers page one board gives for two postings identifies neither, so a third board's listing stays too.
        var landing = Apply(
            Job("Driver", "indeed", "https://www.indeed.com/viewjob?jk=driver", "https://company.example/careers"),
            Job("Cook", "indeed", "https://www.indeed.com/viewjob?jk=cook", "https://company.example/careers"),
            Job("Cashier", "linkedin", "https://www.linkedin.com/jobs/view/888", "https://company.example/careers"));
        Check(Titles(landing) == "Driver, Cook, Cashier", $"Shared landing page merge left: {Titles(landing)}");

        // A bridge never joins two different postings of one board.
        var bridge = Apply(
            Job("Driver", "indeed", "https://www.indeed.com/viewjob?jk=driver", "https://company.example/jobs/1"),
            Job("Driver", "linkedin", "https://www.linkedin.com/jobs/view/5", "https://company.example/jobs/1"),
            Job("Driver", "linkedin", "https://www.linkedin.com/jobs/view/5", "https://company.example/jobs/2"),
            Job("Cook", "indeed", "https://www.indeed.com/viewjob?jk=cook", "https://company.example/jobs/2"));
        Check(Titles(bridge) == "Driver, Cook" && bridge.Jobs[0].Sources.Count == 3,
            $"Bridge across one board's postings left: {Titles(bridge)}");

        // A posting-specific direct URL still merges one vacancy listed by two boards.
        var specific = Apply(
            Job("Driver", "indeed", "https://www.indeed.com/viewjob?jk=driver", "https://company.example/jobs/42"),
            Job("Driver", "linkedin", "https://www.linkedin.com/jobs/view/999", "https://company.example/jobs/42"));
        Check(specific.Jobs.Count == 1 && specific.DuplicatesRemoved == 1 && specific.Jobs[0].Sources.Count == 2,
            $"A posting-specific direct URL did not merge one vacancy ({specific.Jobs.Count} left)");
        sw.Stop();

        return Task.FromResult(new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Homepages and shared landing pages merge nothing; posting-specific links still merge" : string.Join("; ", errors),
            sw.Elapsed, null));
    }

    private static JobSearchResponse Apply(params JobResult[] jobs)
    {
        var response = new JobSearchResponse { Jobs = [.. jobs], TotalResults = jobs.Length };
        JobDeduplicator.Apply(response);
        return response;
    }

    private static string Titles(JobSearchResponse response) => string.Join(", ", response.Jobs.Select(j => j.Title));

    private static JobResult Job(string title, string site, string url, string direct) =>
        new() { Title = title, SiteName = site, JobUrl = url, JobUrlDirect = direct };
}
