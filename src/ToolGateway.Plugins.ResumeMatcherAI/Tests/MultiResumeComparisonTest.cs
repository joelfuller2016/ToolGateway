using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ResumeMatcherAI.Models;

namespace ToolGateway.Plugins.ResumeMatcherAI.Tests;

/// <summary>
/// Scores two resumes against the same JD: one that matches well and one that does not.
/// Verifies the matching resume scores higher than the non-matching one.
/// PASS if the good-fit resume outscores the poor-fit resume.
/// </summary>
public sealed class MultiResumeComparisonTest : IPluginTest<ResumeMatcherPlugin>
{
    private readonly ResumeMatcherService _service;

    public MultiResumeComparisonTest(ResumeMatcherService service)
    {
        _service = service;
    }

    public string TestName => "multi-resume-comparison";
    public string Description => "Scores a well-matched and a poorly-matched resume against the same JD and verifies the good resume scores higher";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "resume-matcher-ai";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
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

            // Good-fit resume: matches nearly every requirement
            const string goodResume =
                "Sarah Williams\nSenior Python Developer\n\n" +
                "Experience:\n" +
                "- 7 years of professional Python development\n" +
                "- Built large-scale web applications using Django and Django REST Framework\n" +
                "- Architected microservices deployed on AWS (EC2, Lambda, S3, RDS, SQS)\n" +
                "- PostgreSQL performance tuning, schema design, and migration management\n" +
                "- Designed and documented RESTful APIs consumed by web and mobile clients\n" +
                "- Managed Docker containers orchestrated with Kubernetes in production\n" +
                "- Built CI/CD pipelines using GitHub Actions and Jenkins\n" +
                "- Infrastructure as code with Terraform across 3 AWS accounts\n" +
                "- Led a team of 5 backend developers, ran sprint planning and code reviews\n\n" +
                "Education: BS Computer Science, Georgia Tech, 2017\n\n" +
                "Skills: Python, Django, Flask, PostgreSQL, MySQL, AWS, Docker, Kubernetes, " +
                "Terraform, REST APIs, CI/CD, Git, Linux, Agile/Scrum";

            // Poor-fit resume: completely different domain
            const string poorResume =
                "Robert Johnson\nRegistered Nurse (RN)\n\n" +
                "Experience:\n" +
                "- 8 years of clinical nursing in emergency and critical care units\n" +
                "- Administered medications and monitored patient vital signs\n" +
                "- Coordinated patient care plans with physicians and specialists\n" +
                "- Trained new nursing staff on hospital protocols and procedures\n" +
                "- Managed patient records using Epic electronic health records system\n\n" +
                "Education: BSN Nursing, Emory University, 2016\n\n" +
                "Certifications: BLS, ACLS, PALS, CCRN\n\n" +
                "Skills: Patient assessment, medication administration, wound care, " +
                "IV therapy, electronic health records, team coordination, triage";

            var goodRequest = new ScoreRequest(goodResume, jobDescription, null);
            var poorRequest = new ScoreRequest(poorResume, jobDescription, null);

            var goodResult = await _service.ScoreResumeAsync(goodRequest, ct);
            var poorResult = await _service.ScoreResumeAsync(poorRequest, ct);
            sw.Stop();

            if (goodResult.Score is < 0 or > 100)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    $"Good resume score {goodResult.Score} is outside valid range 0-100", sw.Elapsed, null);
            }

            if (poorResult.Score is < 0 or > 100)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    $"Poor resume score {poorResult.Score} is outside valid range 0-100", sw.Elapsed, null);
            }

            if (goodResult.Score <= poorResult.Score)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    $"Ranking incorrect: good-fit resume ({goodResult.Score}) did not outscore " +
                    $"poor-fit resume ({poorResult.Score})",
                    sw.Elapsed, $"Good={goodResult.Score}, Poor={poorResult.Score}");
            }

            var gap = goodResult.Score - poorResult.Score;
            return new TestResult(true, TestName, PluginName, Category,
                $"Ranking correct: good-fit resume ({goodResult.Score}) > poor-fit resume ({poorResult.Score}), " +
                $"gap={gap} points. Good keywords: [{string.Join(", ", goodResult.MatchingKeywords.Take(5))}], " +
                $"Poor keywords: [{string.Join(", ", poorResult.MatchingKeywords.Take(5))}]",
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Multi-resume comparison test failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
