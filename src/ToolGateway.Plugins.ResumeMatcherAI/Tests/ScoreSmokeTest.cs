using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ResumeMatcherAI.Models;

namespace ToolGateway.Plugins.ResumeMatcherAI.Tests;

/// <summary>
/// Integration smoke test that sends a sample resume and job description to the
/// score endpoint and verifies the response contains a valid 0-100 score.
/// </summary>
public sealed class ScoreSmokeTest : IPluginTest<ResumeMatcherPlugin>
{
    private readonly ResumeMatcherService _service;

    public ScoreSmokeTest(ResumeMatcherService service)
    {
        _service = service;
    }

    public string TestName => "score-smoke";
    public string Description => "Scores a sample resume against a sample job description and verifies a 0-100 score";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "resume-matcher-ai";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            const string sampleResume =
                "Jane Smith\nSenior Software Engineer\n" +
                "Experience: 5 years C#, .NET, Azure, SQL Server, REST APIs\n" +
                "Education: BS Computer Science\n" +
                "Skills: ASP.NET Core, Entity Framework, Docker, CI/CD, Git";

            const string sampleJd =
                "Senior .NET Developer\n" +
                "Requirements: 5+ years C#, .NET experience, Azure cloud services, " +
                "SQL Server, REST API design, microservices architecture, Docker, CI/CD pipelines";

            var request = new ScoreRequest(sampleResume, sampleJd, null);
            var result = await _service.ScoreResumeAsync(request, ct);
            sw.Stop();

            if (result.Score is < 0 or > 100)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    $"Score {result.Score} is outside valid range 0-100", sw.Elapsed, null);
            }

            return new TestResult(true, TestName, PluginName, Category,
                $"Score: {result.Score}/100, {result.MatchingKeywords.Count} matching keywords, " +
                $"{result.MissingKeywords.Count} missing keywords",
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Score smoke test failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
