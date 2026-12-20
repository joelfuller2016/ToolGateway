using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Verifies the running gateway maps none of a disabled plugin's routes. Each disabled plugin maps its routes into
/// a separate route builder, which only lists them; the test then looks for those routes among the host's endpoints.
/// </summary>
public sealed class PluginRouteRegistrationTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IServiceProvider _services;
    private readonly IPluginManager _plugins;
    private readonly EndpointDataSource _endpoints;

    public PluginRouteRegistrationTest(IServiceProvider services, IPluginManager plugins, EndpointDataSource endpoints)
    {
        _services = services;
        _plugins = plugins;
        _endpoints = endpoints;
    }

    public string TestName => "plugin-route-registration";
    public string Description => "Verifies the gateway maps no routes for disabled plugins";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var checkedPlugins = new List<string>();
        var live = Routes(_endpoints);
        if (!live.Contains("GET /api/plugins"))
            errors.Add("The host's endpoints do not include GET /api/plugins, so they were not read");

        foreach (var name in _plugins.GetRegisteredPlugins().Select(p => p.Name))
        {
            if (_plugins.GetPluginConfig(name) is { Enabled: true })
                continue;

            var own = new RouteList(_services);
            _plugins.GetPlugin(name)!.RegisterRoutes(own);
            var routes = own.DataSources.SelectMany(Routes).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var mapped = routes.Where(live.Contains).Order(StringComparer.Ordinal).ToList();
            if (mapped.Count > 0)
                errors.Add($"disabled plugin {name} still maps {string.Join(", ", mapped)}");
            checkedPlugins.Add($"{name} ({routes.Count})");
        }

        if (checkedPlugins.Count > 0 && !checkedPlugins.Any(p => !p.EndsWith(" (0)", StringComparison.Ordinal)))
            errors.Add("No disabled plugin listed any route, so nothing was checked");
        sw.Stop();

        return Task.FromResult(errors.Count == 0
            ? new TestResult(true, TestName, PluginName, Category,
                $"No route of the {checkedPlugins.Count} disabled plugin(s) is mapped: {string.Join(", ", checkedPlugins)}",
                sw.Elapsed, null)
            : new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} route problem(s): {string.Join("; ", errors)}", sw.Elapsed, string.Join("; ", errors)));
    }

    private static HashSet<string> Routes(EndpointDataSource source) =>
        source.Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["*"])
                .Select(method => $"{method} {e.RoutePattern.RawText}"))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Collects the routes a plugin maps without adding them to the host.</summary>
    private sealed class RouteList(IServiceProvider services) : IEndpointRouteBuilder
    {
        public IServiceProvider ServiceProvider { get; } = services;
        public ICollection<EndpointDataSource> DataSources { get; } = new List<EndpointDataSource>();
        public IApplicationBuilder CreateApplicationBuilder() => new ApplicationBuilder(ServiceProvider);
    }
}
