using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Verifies the proxy API registry loaded configurations from appsettings.json.
/// </summary>
public sealed class ProxyRegistryLoadTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly ProxyApiRegistry _registry;

    public ProxyRegistryLoadTest(ProxyApiRegistry registry) => _registry = registry;

    public string TestName => "proxy-registry-loaded";
    public string Description => "Checks that proxy API configurations were loaded from appsettings.json";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "proxy";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var apis = _registry.GetAll();
        sw.Stop();

        if (apis.Count == 0)
        {
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                "No proxy APIs configured. Add APIs to the Proxy section in appsettings.json",
                sw.Elapsed, null));
        }

        return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
            $"{apis.Count} proxy API(s) loaded: {string.Join(", ", apis.Select(a => a.Name))}",
            sw.Elapsed, null));
    }
}
