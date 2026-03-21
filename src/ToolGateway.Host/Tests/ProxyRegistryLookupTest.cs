using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Verifies that each configured proxy API can be looked up by name (case-insensitive).
/// </summary>
public sealed class ProxyRegistryLookupTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly ProxyApiRegistry _registry;

    public ProxyRegistryLookupTest(ProxyApiRegistry registry) => _registry = registry;

    public string TestName => "proxy-registry-lookup";
    public string Description => "Verifies each configured API can be resolved by name (case-insensitive)";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "proxy";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var apis = _registry.GetAll();

        if (apis.Count == 0)
        {
            sw.Stop();
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                "No APIs configured to test", sw.Elapsed, null));
        }

        var failures = new List<string>();
        foreach (var api in apis)
        {
            // Test exact match
            if (_registry.GetApi(api.Name) is null)
                failures.Add($"Exact lookup failed for '{api.Name}'");

            // Test case-insensitive
            if (_registry.GetApi(api.Name.ToUpperInvariant()) is null)
                failures.Add($"Case-insensitive lookup failed for '{api.Name.ToUpperInvariant()}'");
        }

        sw.Stop();

        if (failures.Count > 0)
        {
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                $"{failures.Count} lookup failure(s)", sw.Elapsed,
                string.Join("\n", failures)));
        }

        return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
            $"All {apis.Count} APIs resolve correctly (exact + case-insensitive)",
            sw.Elapsed, null));
    }
}
