using System.Diagnostics;
using System.Text.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Verifies the plugin list API returns valid JSON with registered plugins.
/// </summary>
public sealed class PluginListEndpointTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IConfiguration _configuration;
    private readonly IPluginManager _pluginManager;
    private readonly IHttpClientFactory _httpClientFactory;

    public PluginListEndpointTest(IConfiguration configuration, IPluginManager pluginManager, IHttpClientFactory httpClientFactory)
    {
        _configuration = configuration;
        _pluginManager = pluginManager;
        _httpClientFactory = httpClientFactory;
    }

    public string TestName => "plugin-list-endpoint";
    public string Description => "Verifies GET /api/plugins returns JSON array matching registered plugins";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var baseUrl = GetBaseUrl();

        using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);
        client.Timeout = TimeSpan.FromSeconds(5);

        try
        {
            var response = await client.GetAsync($"{baseUrl}/api/plugins", ct);
            if (!response.IsSuccessStatusCode)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"GET /api/plugins returned {(int)response.StatusCode}", sw.Elapsed, null);
            }

            var json = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);

            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "Response is not a JSON array", sw.Elapsed, null);
            }

            var apiCount = doc.RootElement.GetArrayLength();
            var registeredCount = _pluginManager.GetRegisteredPlugins().Count();

            sw.Stop();

            if (apiCount != registeredCount)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    $"API returned {apiCount} plugins but {registeredCount} are registered",
                    sw.Elapsed, null);
            }

            return new TestResult(true, TestName, PluginName, Category,
                $"Plugin list returned {apiCount} plugin(s) matching registry",
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"GET /api/plugins failed: {ex.Message}", sw.Elapsed, ex.Message);
        }
    }

    private string GetBaseUrl()
    {
        var urls = _configuration["urls"] ?? "http://localhost:5234";
        return urls.Split(';').First().Trim();
    }
}
