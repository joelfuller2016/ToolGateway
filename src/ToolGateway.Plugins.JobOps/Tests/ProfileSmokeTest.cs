using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobOps.Tests;

/// <summary>
/// Calls the profile status endpoint and verifies it responds.
/// </summary>
public sealed class ProfileSmokeTest : IPluginTest<JobOpsPlugin>
{
    private readonly JobOpsService _service;

    public ProfileSmokeTest(JobOpsService service)
    {
        _service = service;
    }

    public string TestName => "profile-smoke";
    public string Description => "Calls GET /api/profile/status and verifies a response";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "jobops";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var profile = await _service.GetProfileAsync(ct);
            sw.Stop();

            if (profile is null)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    "Profile endpoint returned null (container may not be running)", sw.Elapsed, null);
            }

            var hasProfile = profile.HasProfile ? "profile configured" : "no profile yet";
            return new TestResult(true, TestName, PluginName, Category,
                $"Profile endpoint responded ({hasProfile})", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Profile fetch failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
