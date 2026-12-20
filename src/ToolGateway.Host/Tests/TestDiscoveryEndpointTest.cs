using System.Diagnostics;
using System.Text.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Verifies GET /api/tests returns discovered test metadata matching internal discovery.
/// </summary>
public sealed class TestDiscoveryEndpointTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IConfiguration _configuration;
    private readonly ITestDiscoveryService _discovery;
    private readonly IHttpClientFactory _httpClientFactory;

    public TestDiscoveryEndpointTest(IConfiguration configuration, ITestDiscoveryService discovery, IHttpClientFactory httpClientFactory)
    {
        _configuration = configuration;
        _discovery = discovery;
        _httpClientFactory = httpClientFactory;
    }

    public string TestName => "test-discovery-endpoint";
    public string Description => "Verifies GET /api/tests returns JSON matching internal test discovery";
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
            var response = await client.GetAsync($"{baseUrl}/api/tests", ct);
            if (!response.IsSuccessStatusCode)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"GET /api/tests returned {(int)response.StatusCode}", sw.Elapsed, null);
            }

            var json = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);

            // Count plugins from the API response
            var apiPluginCount = doc.RootElement.EnumerateObject().Count();

            // Count plugins from internal discovery
            var internalTests = _discovery.DiscoverTests();
            var internalPluginCount = internalTests.Count;

            sw.Stop();

            if (apiPluginCount != internalPluginCount)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    $"API returned {apiPluginCount} plugin groups, internal has {internalPluginCount}",
                    sw.Elapsed, null);
            }

            var totalTests = internalTests.Values
                .SelectMany(g => g.TestsByCategory.Values)
                .Sum(t => t.Count);

            return new TestResult(true, TestName, PluginName, Category,
                $"Test discovery endpoint returned {apiPluginCount} plugin(s), {totalTests} total tests",
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"GET /api/tests failed: {ex.Message}", sw.Elapsed, ex.Message);
        }
    }

    private string GetBaseUrl()
    {
        var urls = _configuration["urls"] ?? "http://localhost:5234";
        return urls.Split(';').First().Trim();
    }
}
