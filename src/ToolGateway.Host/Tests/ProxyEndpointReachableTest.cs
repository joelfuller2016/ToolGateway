using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Checks that the proxy management API endpoints are reachable on the running gateway.
/// </summary>
public sealed class ProxyEndpointReachableTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IConfiguration _configuration;
    private readonly IHttpClientFactory _httpClientFactory;

    public ProxyEndpointReachableTest(IConfiguration configuration, IHttpClientFactory httpClientFactory) =>
        (_configuration, _httpClientFactory) = (configuration, httpClientFactory);

    public string TestName => "proxy-api-reachable";
    public string Description => "Verifies /api/proxy/apis and /api/proxy/logs endpoints respond";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "proxy";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        // Determine the listening URL from configuration
        var urls = _configuration["urls"] ?? "http://localhost:5234";
        var baseUrl = urls.Split(';').First().Trim();

        using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);
        client.Timeout = TimeSpan.FromSeconds(5);

        // Test /api/proxy/apis
        try
        {
            var response = await client.GetAsync($"{baseUrl}/api/proxy/apis", ct);
            if (!response.IsSuccessStatusCode)
                errors.Add($"GET /api/proxy/apis returned {(int)response.StatusCode}");
        }
        catch (Exception ex)
        {
            errors.Add($"GET /api/proxy/apis failed: {ex.Message}");
        }

        // Test /api/proxy/logs
        try
        {
            var response = await client.GetAsync($"{baseUrl}/api/proxy/logs", ct);
            if (!response.IsSuccessStatusCode)
                errors.Add($"GET /api/proxy/logs returned {(int)response.StatusCode}");
        }
        catch (Exception ex)
        {
            errors.Add($"GET /api/proxy/logs failed: {ex.Message}");
        }

        sw.Stop();

        if (errors.Count > 0)
        {
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} endpoint error(s)", sw.Elapsed,
                string.Join("\n", errors))).Result;
        }

        return new TestResult(true, TestName, PluginName, Category,
            "Proxy management API endpoints responding",
            sw.Elapsed, null);
    }
}
