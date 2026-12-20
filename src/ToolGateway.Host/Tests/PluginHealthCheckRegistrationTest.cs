using System.Diagnostics;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Verifies the running gateway registers health checks only for enabled plugins, so a disabled plugin's
/// absent daemon or container cannot hold <c>/health</c> and <c>/health/ready</c> at 503.
/// </summary>
public sealed class PluginHealthCheckRegistrationTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IOptions<HealthCheckServiceOptions> _healthChecks;
    private readonly IPluginManager _plugins;

    public PluginHealthCheckRegistrationTest(IOptions<HealthCheckServiceOptions> healthChecks, IPluginManager plugins)
    {
        _healthChecks = healthChecks;
        _plugins = plugins;
    }

    public string TestName => "plugin-health-check-registration";
    public string Description => "Verifies the gateway registers health checks only for enabled plugins";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var registered = new List<string>();

        foreach (var check in _healthChecks.Value.Registrations.Where(r => r.Tags.Contains("plugin")))
        {
            var plugin = check.Tags.FirstOrDefault(tag => tag != "plugin" && _plugins.GetPlugin(tag) is not null);
            if (plugin is null)
                errors.Add($"{check.Name} is tagged with no registered plugin");
            else if (_plugins.GetPluginConfig(plugin) is not { Enabled: true })
                errors.Add($"{check.Name} is registered for the disabled plugin {plugin}");
            else
                registered.Add(check.Name);
        }

        var disabled = _plugins.GetRegisteredPlugins().Select(p => p.Name)
            .Where(name => _plugins.GetPluginConfig(name) is not { Enabled: true }).ToList();
        sw.Stop();

        return Task.FromResult(errors.Count == 0
            ? new TestResult(true, TestName, PluginName, Category,
                $"Checks registered only for enabled plugins: [{string.Join(", ", registered)}]; none for the " +
                $"{disabled.Count} disabled plugin(s) [{string.Join(", ", disabled)}]", sw.Elapsed, null)
            : new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} health check(s) belong to disabled or unknown plugins: {string.Join("; ", errors)}",
                sw.Elapsed, string.Join("; ", errors)));
    }
}
