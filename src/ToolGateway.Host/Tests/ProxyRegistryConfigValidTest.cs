using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Validates that all configured proxy APIs have valid configuration values.
/// </summary>
public sealed class ProxyRegistryConfigValidTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly ProxyApiRegistry _registry;

    public ProxyRegistryConfigValidTest(ProxyApiRegistry registry) => _registry = registry;

    public string TestName => "proxy-config-valid";
    public string Description => "Validates all proxy API configs have required fields and sensible values";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "proxy";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var apis = _registry.GetAll();
        var errors = new List<string>();

        foreach (var api in apis)
        {
            if (string.IsNullOrWhiteSpace(api.Name))
                errors.Add("API with empty Name found");

            if (string.IsNullOrWhiteSpace(api.BaseUrl))
                errors.Add($"'{api.Name}': BaseUrl is empty");
            else if (!Uri.TryCreate(api.BaseUrl, UriKind.Absolute, out var uri) ||
                     (uri.Scheme != "http" && uri.Scheme != "https"))
                errors.Add($"'{api.Name}': BaseUrl '{api.BaseUrl}' is not a valid HTTP URL");

            if (api.TimeoutSeconds <= 0)
                errors.Add($"'{api.Name}': TimeoutSeconds must be positive (got {api.TimeoutSeconds})");

            if (api.TimeoutSeconds > 300)
                errors.Add($"'{api.Name}': TimeoutSeconds={api.TimeoutSeconds} seems excessive (>5 min)");
        }

        sw.Stop();

        if (errors.Count > 0)
        {
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} config validation error(s)", sw.Elapsed,
                string.Join("\n", errors)));
        }

        return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
            $"All {apis.Count} API configurations are valid",
            sw.Elapsed, null));
    }
}
