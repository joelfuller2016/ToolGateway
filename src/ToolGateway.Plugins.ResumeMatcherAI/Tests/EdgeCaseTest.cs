using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ResumeMatcherAI.Models;

namespace ToolGateway.Plugins.ResumeMatcherAI.Tests;

/// <summary>
/// Tests edge-case inputs that should not crash the service:
/// empty resume text, very short JD, and a resume that is just "N/A".
/// PASS if all edge cases are handled gracefully (error or low score, no crash).
/// </summary>
public sealed class EdgeCaseTest : IPluginTest<ResumeMatcherPlugin>
{
    private readonly ResumeMatcherService _service;

    public EdgeCaseTest(ResumeMatcherService service)
    {
        _service = service;
    }

    public string TestName => "edge-cases";
    public string Description => "Tests empty resume, very short JD, and 'N/A' resume to verify graceful handling without crashes";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "resume-matcher-ai";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var results = new List<string>();
        var failures = new List<string>();

        const string standardJd =
            "Senior Python Developer\n\n" +
            "Requirements: 5+ years Python, Django, AWS, PostgreSQL, Docker, REST APIs";

        const string standardResume =
            "Jane Doe\nSoftware Engineer\n" +
            "Skills: Python, Django, AWS, PostgreSQL, Docker\n" +
            "Experience: 6 years backend development";

        // Case 1: Empty resume text
        try
        {
            var request = new ScoreRequest("", standardJd, null);
            var result = await _service.ScoreResumeAsync(request, ct);

            // Either an error/exception or a very low score is acceptable
            if (result.Score is < 0 or > 100)
                failures.Add($"Empty resume: score {result.Score} outside 0-100 range");
            else
                results.Add($"Empty resume: score={result.Score} (OK, handled gracefully)");
        }
        catch (InvalidOperationException ex)
        {
            // Expected — service may reject empty input by throwing
            results.Add($"Empty resume: threw InvalidOperationException '{ex.Message}' (OK, expected)");
        }
        catch (HttpRequestException ex)
        {
            // API rejection is also acceptable
            results.Add($"Empty resume: API rejected with HttpRequestException '{ex.Message}' (OK)");
        }
        catch (Exception ex)
        {
            failures.Add($"Empty resume: unexpected {ex.GetType().Name}: {ex.Message}");
        }

        // Case 2: Very short JD (< 10 words)
        try
        {
            var request = new ScoreRequest(standardResume, "Python job needed", null);
            var result = await _service.ScoreResumeAsync(request, ct);

            if (result.Score is < 0 or > 100)
                failures.Add($"Short JD: score {result.Score} outside 0-100 range");
            else
                results.Add($"Short JD: score={result.Score} (OK, handled gracefully)");
        }
        catch (InvalidOperationException ex)
        {
            results.Add($"Short JD: threw InvalidOperationException '{ex.Message}' (OK)");
        }
        catch (HttpRequestException ex)
        {
            results.Add($"Short JD: API rejected with HttpRequestException '{ex.Message}' (OK)");
        }
        catch (Exception ex)
        {
            failures.Add($"Short JD: unexpected {ex.GetType().Name}: {ex.Message}");
        }

        // Case 3: Resume that's just "N/A"
        try
        {
            var request = new ScoreRequest("N/A", standardJd, null);
            var result = await _service.ScoreResumeAsync(request, ct);

            if (result.Score is < 0 or > 100)
            {
                failures.Add($"N/A resume: score {result.Score} outside 0-100 range");
            }
            else if (result.Score > 30)
            {
                // A resume of "N/A" scoring above 30 is suspicious but not a crash
                results.Add($"N/A resume: score={result.Score} (unexpectedly high but no crash)");
            }
            else
            {
                results.Add($"N/A resume: score={result.Score} (OK, low score as expected)");
            }
        }
        catch (InvalidOperationException ex)
        {
            results.Add($"N/A resume: threw InvalidOperationException '{ex.Message}' (OK)");
        }
        catch (HttpRequestException ex)
        {
            results.Add($"N/A resume: API rejected with HttpRequestException '{ex.Message}' (OK)");
        }
        catch (Exception ex)
        {
            failures.Add($"N/A resume: unexpected {ex.GetType().Name}: {ex.Message}");
        }

        sw.Stop();

        if (failures.Count > 0)
        {
            return new TestResult(false, TestName, PluginName, Category,
                $"{failures.Count}/3 edge cases failed: {string.Join("; ", failures)}. " +
                $"Handled: {string.Join("; ", results)}",
                sw.Elapsed, string.Join("; ", failures));
        }

        return new TestResult(true, TestName, PluginName, Category,
            $"All 3 edge cases handled gracefully. {string.Join("; ", results)}",
            sw.Elapsed, null);
    }
}
