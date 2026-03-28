using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ResumeMatcherAI.Models;

namespace ToolGateway.Plugins.ResumeMatcherAI.Tests;

/// <summary>
/// Integration smoke test that extracts keywords from a sample job description
/// and verifies the response contains categorized keyword lists.
/// </summary>
public sealed class KeywordsSmokeTest : IPluginTest<ResumeMatcherPlugin>
{
    private readonly ResumeMatcherService _service;

    public KeywordsSmokeTest(ResumeMatcherService service)
    {
        _service = service;
    }

    public string TestName => "keywords-smoke";
    public string Description => "Extracts keywords from a sample job description and verifies categorized results";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "resume-matcher-ai";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            const string sampleJd =
                "Senior .NET Developer\n" +
                "Requirements: 5+ years C#, .NET experience, Azure cloud services, " +
                "SQL Server, REST API design, microservices architecture, Docker, CI/CD pipelines.\n" +
                "Preferred: Kubernetes, Terraform, team leadership, strong communication skills.\n" +
                "Soft skills: collaboration, problem-solving, mentoring junior developers.";

            var request = new KeywordsRequest(sampleJd, null);
            var result = await _service.ExtractKeywordsAsync(request, ct);
            sw.Stop();

            var totalKeywords = result.RequiredKeywords.Count + result.PreferredKeywords.Count
                + result.TechnicalSkills.Count + result.SoftSkills.Count;

            if (totalKeywords == 0)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    "No keywords extracted from the job description", sw.Elapsed, null);
            }

            return new TestResult(true, TestName, PluginName, Category,
                $"Extracted {totalKeywords} keywords: {result.RequiredKeywords.Count} required, " +
                $"{result.PreferredKeywords.Count} preferred, {result.TechnicalSkills.Count} technical, " +
                $"{result.SoftSkills.Count} soft skills",
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Keywords smoke test failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
