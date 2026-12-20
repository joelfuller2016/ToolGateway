using System.Diagnostics;
using System.Net;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Verifies GET /api/plugins/{name} returns details for known plugins
/// and 404 for unknown plugins.
/// </summary>
public sealed class PluginDetailEndpointTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IConfiguration _configuration;
    private readonly IPluginManager _pluginManager;
    private readonly IHttpClientFactory _httpClientFactory;

    public PluginDetailEndpointTest(IConfiguration configuration, IPluginManager pluginManager, IHttpClientFactory httpClientFactory)
    {
        _configuration = configuration;
        _pluginManager = pluginManager;
        _httpClientFactory = httpClientFactory;
    }

    public string TestName => "plugin-detail-endpoint";
    public string Description => "Verifies GET /api/plugins/{name} returns detail for known plugins and 404 for unknown";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var baseUrl = GetBaseUrl();

        using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);
        client.Timeout = TimeSpan.FromSeconds(5);

        // Test each registered plugin
        var plugins = _pluginManager.GetRegisteredPlugins().ToList();
        foreach (var plugin in plugins)
        {
            try
            {
                var response = await client.GetAsync($"{baseUrl}/api/plugins/{plugin.Name}", ct);
                if (!response.IsSuccessStatusCode)
                    errors.Add($"GET /api/plugins/{plugin.Name} returned {(int)response.StatusCode}");
            }
            catch (Exception ex)
            {
                errors.Add($"GET /api/plugins/{plugin.Name} failed: {ex.Message}");
            }
        }

        // Test unknown plugin returns 404
        try
        {
            var response = await client.GetAsync($"{baseUrl}/api/plugins/__nonexistent__", ct);
            if (response.StatusCode != HttpStatusCode.NotFound)
                errors.Add($"GET /api/plugins/__nonexistent__ returned {(int)response.StatusCode}, expected 404");
        }
        catch (Exception ex)
        {
            errors.Add($"GET /api/plugins/__nonexistent__ failed: {ex.Message}");
        }

        sw.Stop();

        if (errors.Count > 0)
        {
            return new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} error(s)", sw.Elapsed,
                string.Join("\n", errors));
        }

        return new TestResult(true, TestName, PluginName, Category,
            $"Detail endpoint correct for {plugins.Count} plugin(s) + 404 for unknown",
            sw.Elapsed, null);
    }

    private string GetBaseUrl()
    {
        var urls = _configuration["urls"] ?? "http://localhost:5234";
        return urls.Split(';').First().Trim();
    }
}
