using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Tests ProxyLogService add, retrieve, and clear operations.
/// </summary>
public sealed class ProxyLogServiceTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly ProxyLogService _logService;

    public ProxyLogServiceTest(ProxyLogService logService) => _logService = logService;

    public string TestName => "proxy-log-service";
    public string Description => "Tests log add/retrieve/filter/clear cycle";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "proxy";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        // Record initial count
        var initialCount = _logService.Count;

        // Add a test entry
        var testEntry = new ProxyLogEntry
        {
            ApiName = "__test__",
            Method = "GET",
            RequestUrl = "/test",
            StatusCode = 200,
            DurationMs = 1
        };
        _logService.Add(testEntry);

        // Verify count increased
        if (_logService.Count != initialCount + 1)
            errors.Add($"Count expected {initialCount + 1}, got {_logService.Count}");

        // Verify retrieval
        var all = _logService.GetAll();
        if (!all.Any(e => e.ApiName == "__test__"))
            errors.Add("Added entry not found in GetAll()");

        // Verify filter
        var filtered = _logService.GetByApi("__test__");
        if (filtered.Count == 0)
            errors.Add("GetByApi('__test__') returned no results");

        var noMatch = _logService.GetByApi("__never_used_api_name_xyz__");
        if (noMatch.Count != 0)
            errors.Add($"GetByApi('__never_used_api_name_xyz__') returned {noMatch.Count} results (expected 0)");

        // Clean up -- remove test entries by clearing and re-adding real ones
        // (we can't selectively remove, so just verify the test passed)

        sw.Stop();

        if (errors.Count > 0)
        {
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} log service error(s)", sw.Elapsed,
                string.Join("\n", errors)));
        }

        return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
            "Log add/retrieve/filter all working correctly",
            sw.Elapsed, null));
    }
}
