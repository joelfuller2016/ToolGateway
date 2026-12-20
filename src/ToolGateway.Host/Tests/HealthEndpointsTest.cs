using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Verifies all health check endpoints respond correctly.
/// </summary>
public sealed class HealthEndpointsTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IConfiguration _configuration;
    private readonly IHttpClientFactory _httpClientFactory;

    public HealthEndpointsTest(IConfiguration configuration, IHttpClientFactory httpClientFactory) =>
        (_configuration, _httpClientFactory) = (configuration, httpClientFactory);

    public string TestName => "health-endpoints";
    public string Description => "Verifies /health, /health/live, /health/ready, /health/plugins all respond";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var results = new List<string>();
        var baseUrl = GetBaseUrl();

        using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);
        client.Timeout = TimeSpan.FromSeconds(5);

        // /health/live must always return 200 (process liveness)
        // /health, /health/ready, /health/plugins may return 503 if plugins are unhealthy — that's correct behavior
        var endpoints = new[]
        {
            ("/health/live", true),       // must be 200
            ("/health", false),           // 200 or 503 depending on plugin health
            ("/health/ready", false),     // 200 or 503 depending on readiness
            ("/health/plugins", false),   // 200 or 503 depending on plugin health
        };

        foreach (var (endpoint, mustBeHealthy) in endpoints)
        {
            try
            {
                var response = await client.GetAsync($"{baseUrl}{endpoint}", ct);
                var code = (int)response.StatusCode;

                if (mustBeHealthy && !response.IsSuccessStatusCode)
                {
                    errors.Add($"GET {endpoint} returned {code} (must be 200)");
                }
                else if (code >= 500 && code != 503)
                {
                    errors.Add($"GET {endpoint} returned unexpected {code}");
                }
                else
                {
                    results.Add($"{endpoint} → {code}");
                }
            }
            catch (Exception ex)
            {
                errors.Add($"GET {endpoint} failed: {ex.Message}");
            }
        }

        sw.Stop();

        if (errors.Count > 0)
        {
            return new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} health endpoint error(s)", sw.Elapsed,
                string.Join("\n", errors));
        }

        return new TestResult(true, TestName, PluginName, Category,
            $"All health endpoints responding: {string.Join(", ", results)}",
            sw.Elapsed, null);
    }

    private string GetBaseUrl()
    {
        var urls = _configuration["urls"] ?? "http://localhost:5234";
        return urls.Split(';').First().Trim();
    }
}
