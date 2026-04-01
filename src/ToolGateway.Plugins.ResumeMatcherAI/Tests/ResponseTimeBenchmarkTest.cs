using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ResumeMatcherAI.Models;

namespace ToolGateway.Plugins.ResumeMatcherAI.Tests;

/// <summary>
/// Times 3 sequential score requests and reports avg/min/max response times.
/// PASS if average response time is under 30 seconds (AI calls can be slow).
/// </summary>
public sealed class ResponseTimeBenchmarkTest : IPluginTest<ResumeMatcherPlugin>
{
    private readonly ResumeMatcherService _service;

    public ResponseTimeBenchmarkTest(ResumeMatcherService service)
    {
        _service = service;
    }

    public string TestName => "response-time-benchmark";
    public string Description => "Times 3 sequential score requests and verifies average response time is under 30 seconds";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "resume-matcher-ai";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            // Three distinct resume/JD pairs to avoid caching effects
            var pairs = new (string Resume, string Jd)[]
            {
                (
                    Resume: "Michael Chen\nSenior Software Engineer\n\n" +
                            "Experience: 6 years Python, Django, Flask, AWS, PostgreSQL\n" +
                            "Built REST APIs serving 50k+ daily requests\n" +
                            "Deployed microservices on EC2, Lambda, S3\n" +
                            "Education: MS Computer Science, University of Washington\n" +
                            "Skills: Python, Django, Flask, PostgreSQL, AWS, Docker, Kubernetes, Git",
                    Jd: "Senior Python Developer\n" +
                        "Requirements: 5+ years Python, Django, AWS, PostgreSQL, REST APIs, Docker, CI/CD"
                ),
                (
                    Resume: "Emily Rodriguez\nFull Stack Developer\n\n" +
                            "Experience: 4 years JavaScript, React, Node.js, TypeScript\n" +
                            "Built responsive SPAs with React and Next.js\n" +
                            "Designed GraphQL APIs with Apollo Server\n" +
                            "Education: BS Software Engineering, UT Austin\n" +
                            "Skills: JavaScript, TypeScript, React, Node.js, GraphQL, MongoDB, AWS",
                    Jd: "Full Stack Engineer\n" +
                        "Requirements: 3+ years React, Node.js, TypeScript, GraphQL, AWS, MongoDB"
                ),
                (
                    Resume: "David Park\nDevOps Engineer\n\n" +
                            "Experience: 5 years infrastructure, CI/CD, cloud platforms\n" +
                            "Managed Kubernetes clusters across 3 environments\n" +
                            "Built Terraform modules for multi-region AWS deployments\n" +
                            "Education: BS Computer Engineering, Purdue University\n" +
                            "Skills: Kubernetes, Docker, Terraform, AWS, GitHub Actions, Linux, Prometheus",
                    Jd: "Senior DevOps Engineer\n" +
                        "Requirements: 4+ years Kubernetes, Terraform, AWS, CI/CD, Docker, monitoring"
                )
            };

            var timings = new List<double>();
            var scores = new List<int>();
            var errors = new List<string>();

            for (var i = 0; i < pairs.Length; i++)
            {
                var iterSw = Stopwatch.StartNew();
                var request = new ScoreRequest(pairs[i].Resume, pairs[i].Jd, null);

                try
                {
                    var result = await _service.ScoreResumeAsync(request, ct);
                    iterSw.Stop();

                    timings.Add(iterSw.Elapsed.TotalSeconds);
                    scores.Add(result.Score);
                }
                catch (Exception ex)
                {
                    iterSw.Stop();
                    timings.Add(iterSw.Elapsed.TotalSeconds);
                    errors.Add($"Request #{i + 1}: {ex.GetType().Name}: {ex.Message}");
                }
            }

            sw.Stop();

            if (errors.Count == pairs.Length)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    $"All {pairs.Length} requests failed: {string.Join("; ", errors)}",
                    sw.Elapsed, string.Join("; ", errors));
            }

            var avgTime = timings.Average();
            var minTime = timings.Min();
            var maxTime = timings.Max();

            var passed = avgTime < 30.0;

            var scoreDetail = scores.Count > 0
                ? $"Scores: [{string.Join(", ", scores)}]"
                : "No scores obtained";

            var errorDetail = errors.Count > 0
                ? $" Errors: {string.Join("; ", errors)}."
                : "";

            var message = $"Avg: {avgTime:F1}s, Min: {minTime:F1}s, Max: {maxTime:F1}s. " +
                          $"{scoreDetail}.{errorDetail}";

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
                $"Response time benchmark failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
