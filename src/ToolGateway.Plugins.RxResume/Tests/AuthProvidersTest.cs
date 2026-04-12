using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.RxResume.Tests;

/// <summary>
/// Calls the auth providers endpoint (public, no API key needed) to verify the app is responding.
/// </summary>
public sealed class AuthProvidersTest : IPluginTest<RxResumePlugin>
{
    private readonly RxResumeService _service;
    public AuthProvidersTest(RxResumeService service) => _service = service;

    public string TestName => "auth-providers";
    public string Description => "Calls GET /api/openapi/auth/providers to verify the app responds (no auth needed)";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "rxresume";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var providers = await _service.ListAuthProvidersAsync(ct);
            sw.Stop();

            return providers is not null
                ? new TestResult(true, TestName, PluginName, Category, "Auth providers endpoint responded", sw.Elapsed, null)
                : new TestResult(false, TestName, PluginName, Category, "Auth providers returned null (app may not be running)", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category, $"Failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
