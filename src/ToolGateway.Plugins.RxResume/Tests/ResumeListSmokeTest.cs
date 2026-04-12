using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.RxResume.Tests;

/// <summary>
/// Lists resumes via the API. Requires API key to be configured.
/// </summary>
public sealed class ResumeListSmokeTest : IPluginTest<RxResumePlugin>
{
    private readonly RxResumeService _service;
    private readonly RxResumeConfig _config;

    public ResumeListSmokeTest(RxResumeService service, Microsoft.Extensions.Options.IOptions<RxResumeConfig> config)
    {
        _service = service;
        _config = config.Value;
    }

    public string TestName => "resume-list-smoke";
    public string Description => "Lists resumes via GET /api/openapi/resumes (requires API key)";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "rxresume";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        if (string.IsNullOrWhiteSpace(_config.ApiKey))
        {
            sw.Stop();
            return new TestResult(true, TestName, PluginName, Category,
                "SKIPPED: No API key configured. Create one in RxResume dashboard > Settings > API Keys.", sw.Elapsed, null);
        }

        try
        {
            var resumes = await _service.ListResumesAsync(ct);
            sw.Stop();

            return new TestResult(true, TestName, PluginName, Category,
                $"Found {resumes.Count} resume(s)", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Resume list failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
