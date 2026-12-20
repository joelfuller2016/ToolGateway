using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.JobSpy.Models;

namespace ToolGateway.Plugins.JobSpy.Tests;

/// <summary>
/// Calls <see cref="JobDeduplicator"/> directly: a merged posting keeps the details that only a later listing had,
/// including a listing absorbed by a bridge merge, and never replaces a detail the kept listing already had.
/// </summary>
public sealed class JobMergeBackfillTest : IPluginTest<JobSpyPlugin>
{
    public string TestName => "job-dedup-backfill";
    public string Description => "Keeps populated job details from every merged listing without overwriting the kept listing's values";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "jobspy";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        void Check(bool ok, string error) { if (!ok) errors.Add(error); }

        // A sparse Google listing (the daemon sends missing values as "") followed by the matching Indeed listing.
        var sparse = Apply(
            new JobResult
            {
                Title = "Driver", Company = "", Location = "", Description = "", SiteName = "google",
                JobUrl = "https://www.google.com/search?q=driver&htidocid=abc", JobUrlDirect = "https://company.example/jobs/42"
            },
            new JobResult
            {
                Title = "Truck Driver", Company = "Acme", Location = "Austin, TX", Description = "Drive trucks", SiteName = "indeed",
                JobUrl = "https://www.indeed.com/viewjob?jk=1", JobUrlDirect = "https://company.example/jobs/42", IsRemote = false
            });
        var merged = sparse.Jobs[0];
        Check(sparse.Jobs.Count == 1, $"The matching listings did not merge ({sparse.Jobs.Count} left)");
        Check(merged.Company == "Acme" && merged.Description == "Drive trucks" && merged.Location == "Austin, TX" && merged.IsRemote == false,
            $"Details only the Indeed listing had were lost (company '{merged.Company}', description '{merged.Description}', location '{merged.Location}')");
        Check(merged.Title == "Driver", $"The kept title was overwritten with '{merged.Title}'");
        Check(merged.SiteName == "google" && merged.JobUrl!.StartsWith("https://www.google.com/", StringComparison.Ordinal) && merged.Sources.Count == 2,
            "The kept listing's provenance changed");

        // A bridge: the third listing joins the first (same Indeed job) and the second (same direct URL).
        var bridged = Apply(
            new JobResult { Title = "Driver", Company = "", Location = "Remote", Salary = "", SiteName = "indeed", JobUrl = "https://www.indeed.com/viewjob?jk=7" },
            new JobResult
            {
                Title = "Driver", Company = "", Location = "Austin, TX", Salary = "$50k", JobType = "fulltime", DatePosted = "2026-12-01",
                IsRemote = true, SiteName = "linkedin", JobUrl = "https://www.linkedin.com/jobs/view/555", JobUrlDirect = "https://company.example/jobs/7"
            },
            new JobResult
            {
                Title = "Driver", Company = "Acme", DatePosted = "2026-12-05", SiteName = "indeed",
                JobUrl = "https://www.indeed.com/viewjob?jk=7&utm_source=feed", JobUrlDirect = "https://company.example/jobs/7"
            });
        var kept = bridged.Jobs[0];
        Check(bridged.Jobs.Count == 1 && bridged.DuplicatesRemoved == 2, $"The bridge did not merge all three listings ({bridged.Jobs.Count} left)");
        Check(kept.Salary == "$50k" && kept.JobType == "fulltime" && kept.IsRemote == true && kept.JobUrlDirect == "https://company.example/jobs/7",
            $"Details of the listing absorbed by the bridge were lost (salary '{kept.Salary}', job type '{kept.JobType}')");
        Check(kept.Company == "Acme", $"A detail only the last listing had was lost (company '{kept.Company}')");
        Check(kept.Location == "Remote" && kept.DatePosted == "2026-12-01",
            $"A populated value was overwritten or not taken in response order (location '{kept.Location}', posted '{kept.DatePosted}')");
        sw.Stop();

        return Task.FromResult(new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Merged postings keep every populated detail without overwriting the kept listing" : string.Join("; ", errors),
            sw.Elapsed, null));
    }

    private static JobSearchResponse Apply(params JobResult[] jobs)
    {
        var response = new JobSearchResponse { Jobs = [.. jobs], TotalResults = jobs.Length };
        JobDeduplicator.Apply(response);
        return response;
    }
}
