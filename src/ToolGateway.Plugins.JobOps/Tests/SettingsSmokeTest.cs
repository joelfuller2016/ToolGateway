using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobOps.Tests;

/// <summary>
/// Calls the settings endpoint and verifies a valid JSON response.
/// </summary>
public sealed class SettingsSmokeTest : IPluginTest<JobOpsPlugin>
{
    private readonly JobOpsService _service;

    public SettingsSmokeTest(JobOpsService service)
    {
        _service = service;
    }

    public string TestName => "settings-smoke";
    public string Description => "Calls GET /api/settings and verifies valid JSON is returned";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "jobops";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var settings = await _service.GetSettingsAsync(ct);
            sw.Stop();

            if (settings is null)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    "Settings endpoint returned null (container may not be running)", sw.Elapsed, null);
            }

            return new TestResult(true, TestName, PluginName, Category,
                "Settings endpoint returned valid JSON", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Settings fetch failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
