using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.JobSpy.Models;

namespace ToolGateway.Plugins.JobSpy.Tests;

public sealed class JobDeduplicationTest : IPluginTest<JobSpyPlugin>
{
    public string TestName => "job-deduplication";
    public string PluginName => "jobspy";
    public string Description => "Deduplicates sites and posting identities at the daemon boundary without merging distinct vacancies";
    public TestCategory Category => TestCategory.Unit;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        void Check(bool value, string error) { if (!value) errors.Add(error); }
        using var daemon = new JobDaemonFake();
        var config = new JobSpyConfig { Enabled = true };
        using var service = new JobSpyService(NullLogger<JobSpyService>.Instance, Options.Create(config), daemon);
        var result = await service.ScrapeAsync(new("engineer", SiteName: "indeed, Indeed,linkedin,LINKEDIN"), ct);
        Check(daemon.Calls == 1 && daemon.Sites == "indeed,linkedin", "Repeated provider names caused repeated operations");
        Check(result.Error is null && result.TotalResults == 5 && result.DuplicatesRemoved == 2, "Posting identity deduplication failed");
        Check(result.Jobs[0].Sources.Count == 3, "Merged postings lost source provenance");
        Check(result.Jobs.Count(j => j.JobUrl?.Contains("jk=other") == true) == 1, "Different vacancy query id was merged");
        Check(result.Jobs.Count(j => j.JobUrl is null) == 2, "URL-less jobs were merged by a weak title/company match");
        await service.ScrapeAsync(new("engineer"), ct);
        Check(daemon.Sites == "indeed" && daemon.Calls == 2, "Default provider silently fanned out");
        config.Enabled = false;
        var disabled = await service.ScrapeAsync(new("engineer"), ct);
        Check(disabled.Error is not null && daemon.Calls == 2, "Disabled provider contacted its backend");

        Check(JobDeduplicator.Identity("https://www.linkedin.com/jobs/view/senior-engineer-12345/?trk=a") ==
              JobDeduplicator.Identity("https://uk.linkedin.com/jobs/view/12345?trk=b"), "LinkedIn posting IDs were not normalized");
        Check(JobDeduplicator.Identity("https://jobs.example/Case?id=1") !=
              JobDeduplicator.Identity("https://jobs.example/case?id=1"), "Case-sensitive URL paths merged");
        Check(!new JobSpyConfig().Enabled && !new JobSpyConfig().DaemonAutoStart, "Unused job adapter starts by default");
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Discovery requests and repeated postings are consolidated conservatively" : string.Join("; ", errors), sw.Elapsed, null);
    }
}

internal sealed class JobDaemonFake : HttpMessageHandler
{
    public int Calls { get; private set; }
    public string? Sites { get; private set; }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Calls++;
        using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        Sites = payload.RootElement.GetProperty("site_name").GetString();
        const string body = """
        {"total_results":7,"jobs":[
          {"title":"Engineer","site_name":"indeed","job_url":"https://jobs.example/view?jk=one&utm_source=a","job_url_direct":"https://employer.example/jobs/1"},
          {"title":"Engineer","site_name":"indeed","job_url":"https://jobs.example/view?utm_source=b&jk=one"},
          {"title":"Engineer","site_name":"linkedin","job_url":"https://www.linkedin.com/jobs/view/12345","job_url_direct":"https://employer.example/jobs/1"},
          {"title":"Engineer","site_name":"indeed","job_url":"https://jobs.example/view?jk=other"},
          {"title":"Engineer","site_name":"indeed","job_url":"https://jobs.example/different"},
          {"title":"Engineer","company":"Same employer","location":"Same place"},
          {"title":"Engineer","company":"Same employer","location":"Same place"}
        ]}
        """;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
