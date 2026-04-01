using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ResumeMatcherAI.Models;

namespace ToolGateway.Plugins.ResumeMatcherAI.Tests;

/// <summary>
/// Scores the same resume against the same JD twice and verifies the scores
/// are within 15 points of each other to account for AI variance.
/// PASS if both scores are valid (0-100) and within the tolerance window.
/// </summary>
public sealed class ScoreConsistencyTest : IPluginTest<ResumeMatcherPlugin>
{
    private readonly ResumeMatcherService _service;

    public ScoreConsistencyTest(ResumeMatcherService service)
    {
        _service = service;
    }

    public string TestName => "score-consistency";
    public string Description => "Scores the same resume/JD pair twice and verifies scores are within 15 points of each other";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "resume-matcher-ai";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            const string resume =
                "Michael Chen\nSenior Software Engineer\n\n" +
                "Experience:\n" +
                "- 6 years building web applications with Python, Django, and Flask\n" +
                "- Designed and maintained REST APIs serving 50k+ daily requests\n" +
                "- Deployed microservices on AWS (EC2, Lambda, S3, RDS) with Terraform\n" +
                "- Managed PostgreSQL databases with complex query optimization\n" +
                "- Led a team of 4 engineers, conducted code reviews, mentored juniors\n\n" +
                "Education: MS Computer Science, University of Washington, 2018\n\n" +
                "Skills: Python, Django, Flask, PostgreSQL, AWS, Docker, Kubernetes, " +
                "REST APIs, CI/CD (GitHub Actions), Git, Linux, Agile/Scrum";

            const string jobDescription =
                "Senior Python Developer\n\n" +
                "We are looking for a Senior Python Developer to join our backend team.\n\n" +
                "Requirements:\n" +
                "- 5+ years of Python development experience\n" +
                "- Strong experience with Django or Flask web frameworks\n" +
                "- Experience with AWS cloud services (EC2, Lambda, S3)\n" +
                "- PostgreSQL or MySQL database expertise\n" +
                "- REST API design and implementation\n" +
                "- Experience with Docker and container orchestration\n" +
                "- Familiarity with CI/CD pipelines\n\n" +
                "Nice to have:\n" +
                "- Kubernetes experience\n" +
                "- Terraform or CloudFormation\n" +
                "- Team lead or mentoring experience";

            var request = new ScoreRequest(resume, jobDescription, null);

            var result1 = await _service.ScoreResumeAsync(request, ct);
            var result2 = await _service.ScoreResumeAsync(request, ct);
            sw.Stop();

            if (result1.Score is < 0 or > 100)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    $"First score {result1.Score} is outside valid range 0-100", sw.Elapsed, null);
            }

            if (result2.Score is < 0 or > 100)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    $"Second score {result2.Score} is outside valid range 0-100", sw.Elapsed, null);
            }

            var diff = Math.Abs(result1.Score - result2.Score);
            const int tolerance = 15;

            if (diff > tolerance)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    $"Scores diverged beyond tolerance: {result1.Score} vs {result2.Score} (diff={diff}, max={tolerance})",
                    sw.Elapsed, $"Score difference {diff} exceeds tolerance {tolerance}");
            }

            return new TestResult(true, TestName, PluginName, Category,
                $"Scores are consistent: {result1.Score} and {result2.Score} (diff={diff}, tolerance={tolerance})",
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Score consistency test failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
