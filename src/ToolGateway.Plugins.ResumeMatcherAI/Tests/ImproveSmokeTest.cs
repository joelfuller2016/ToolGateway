using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ResumeMatcherAI.Models;

namespace ToolGateway.Plugins.ResumeMatcherAI.Tests;

/// <summary>
/// Integration smoke test that sends a sample resume and job description to the
/// improve endpoint and verifies the response contains an improved resume with changes.
/// </summary>
public sealed class ImproveSmokeTest : IPluginTest<ResumeMatcherPlugin>
{
    private readonly ResumeMatcherService _service;

    public ImproveSmokeTest(ResumeMatcherService service)
    {
        _service = service;
    }

    public string TestName => "improve-smoke";
    public string Description => "Improves a sample resume and verifies the response contains changes";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "resume-matcher-ai";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            const string sampleResume =
                "John Doe\nSoftware Developer\n" +
                "Experience: 3 years Java, Spring Boot, MySQL\n" +
                "Education: BS Information Technology\n" +
                "Skills: Java, Spring, SQL, REST APIs, Git";

            const string sampleJd =
                "Senior .NET Developer\n" +
                "Requirements: 5+ years C#, .NET, Azure, SQL Server, microservices, Docker";

            var request = new ImproveRequest(sampleResume, sampleJd, "technical skills", null);
            var result = await _service.ImproveResumeAsync(request, ct);
            sw.Stop();

            if (string.IsNullOrWhiteSpace(result.ImprovedResume))
            {
                return new TestResult(false, TestName, PluginName, Category,
                    "Improved resume text is empty", sw.Elapsed, null);
            }

            if (result.ChangesApplied.Count == 0)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    "No changes were applied to the resume", sw.Elapsed, null);
            }

            return new TestResult(true, TestName, PluginName, Category,
                $"Resume improved with {result.ChangesApplied.Count} changes, " +
                $"estimated +{result.EstimatedScoreImprovement} points",
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Improve smoke test failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
