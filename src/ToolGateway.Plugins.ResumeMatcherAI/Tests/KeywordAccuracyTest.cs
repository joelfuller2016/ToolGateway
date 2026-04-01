using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ResumeMatcherAI.Models;

namespace ToolGateway.Plugins.ResumeMatcherAI.Tests;

/// <summary>
/// Uses a known "Senior Python Developer" JD with obvious keywords (Python, Django,
/// AWS, PostgreSQL) and verifies the keyword extraction endpoint captures at least
/// 3 of those 4 known terms across all keyword categories.
/// PASS if keyword extraction captures at least 3 of the 4 expected keywords.
/// </summary>
public sealed class KeywordAccuracyTest : IPluginTest<ResumeMatcherPlugin>
{
    private readonly ResumeMatcherService _service;

    public KeywordAccuracyTest(ResumeMatcherService service)
    {
        _service = service;
    }

    public string TestName => "keyword-accuracy";
    public string Description => "Extracts keywords from a known JD and verifies at least 3 of 4 expected terms (Python, Django, AWS, PostgreSQL) are found";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "resume-matcher-ai";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            const string jobDescription =
                "Senior Python Developer\n\n" +
                "We are hiring a Senior Python Developer to build and maintain our " +
                "backend platform.\n\n" +
                "Requirements:\n" +
                "- 5+ years of professional Python development\n" +
                "- Expert-level Django framework experience (Django REST Framework preferred)\n" +
                "- AWS cloud services: EC2, Lambda, S3, CloudWatch\n" +
                "- PostgreSQL database design, query optimization, and administration\n" +
                "- REST API design and versioning best practices\n" +
                "- Docker containerization and orchestration\n" +
                "- CI/CD pipeline setup and maintenance\n\n" +
                "Nice to have:\n" +
                "- Kubernetes production experience\n" +
                "- Terraform infrastructure as code\n" +
                "- Experience mentoring junior developers";

            // These 4 keywords must appear prominently in the JD and should be easy to extract
            var expectedKeywords = new[] { "Python", "Django", "AWS", "PostgreSQL" };
            const int minimumMatches = 3;

            var request = new KeywordsRequest(jobDescription, null);
            var result = await _service.ExtractKeywordsAsync(request, ct);
            sw.Stop();

            // Combine all keyword categories into a single searchable collection
            var allExtracted = new List<string>();
            allExtracted.AddRange(result.RequiredKeywords);
            allExtracted.AddRange(result.PreferredKeywords);
            allExtracted.AddRange(result.TechnicalSkills);
            allExtracted.AddRange(result.SoftSkills);

            // Normalize to lowercase for case-insensitive matching
            var extractedLower = allExtracted
                .Select(k => k.ToLowerInvariant())
                .ToHashSet();

            var found = new List<string>();
            var missing = new List<string>();

            foreach (var expected in expectedKeywords)
            {
                // Check if any extracted keyword contains the expected term
                var matched = extractedLower.Any(k => k.Contains(expected.ToLowerInvariant()));
                if (matched)
                    found.Add(expected);
                else
                    missing.Add(expected);
            }

            var totalExtracted = allExtracted.Count;
            var categoryBreakdown = $"Required: {result.RequiredKeywords.Count}, " +
                                    $"Preferred: {result.PreferredKeywords.Count}, " +
                                    $"Technical: {result.TechnicalSkills.Count}, " +
                                    $"Soft: {result.SoftSkills.Count}";

            if (found.Count < minimumMatches)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    $"Only {found.Count}/{expectedKeywords.Length} expected keywords found (need {minimumMatches}). " +
                    $"Found: [{string.Join(", ", found)}], Missing: [{string.Join(", ", missing)}]. " +
                    $"Total extracted: {totalExtracted} ({categoryBreakdown})",
                    sw.Elapsed, $"Found {found.Count}/{minimumMatches} required keywords");
            }

            return new TestResult(true, TestName, PluginName, Category,
                $"{found.Count}/{expectedKeywords.Length} expected keywords found: [{string.Join(", ", found)}]. " +
                (missing.Count > 0 ? $"Not found: [{string.Join(", ", missing)}]. " : "") +
                $"Total extracted: {totalExtracted} ({categoryBreakdown})",
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Keyword accuracy test failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
