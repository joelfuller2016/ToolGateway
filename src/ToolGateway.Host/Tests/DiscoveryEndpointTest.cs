using System.Diagnostics;
using System.Text.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Verifies the GET /api/discovery service discovery endpoint returns 200
/// with the expected JSON structure (gateway URL and apis array).
/// </summary>
public sealed class DiscoveryEndpointTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IConfiguration _configuration;
    private readonly IHttpClientFactory _httpClientFactory;

    public DiscoveryEndpointTest(IConfiguration configuration, IHttpClientFactory httpClientFactory) =>
        (_configuration, _httpClientFactory) = (configuration, httpClientFactory);

    public string TestName => "discovery-endpoint";
    public string Description => "Verifies GET /api/discovery returns 200 with gateway and apis fields";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        var urls = _configuration["urls"] ?? "http://localhost:5234";
        var baseUrl = urls.Split(';').First().Trim();

        using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);
        client.Timeout = TimeSpan.FromSeconds(10);

        try
        {
            var response = await client.GetAsync($"{baseUrl}/api/discovery", ct);

            if (!response.IsSuccessStatusCode)
            {
                errors.Add($"GET /api/discovery returned {(int)response.StatusCode}");
            }
            else
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;

                if (!root.TryGetProperty("gateway", out _))
                    errors.Add("Response missing 'gateway' property");

                if (!root.TryGetProperty("apis", out var apisElement))
                {
                    errors.Add("Response missing 'apis' property");
                }
                else if (apisElement.ValueKind != JsonValueKind.Array)
                {
                    errors.Add("'apis' property is not an array");
                }
                else
                {
                    // Validate the shape of each entry in the array
                    foreach (var entry in apisElement.EnumerateArray())
                    {
                        var requiredFields = new[] { "name", "proxyUrl", "directUrl", "healthy", "description" };
                        foreach (var field in requiredFields)
                        {
                            if (!entry.TryGetProperty(field, out _))
                                errors.Add($"API entry missing '{field}' property");
                        }
                        // Only validate the first entry to keep the test focused
                        break;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            errors.Add($"GET /api/discovery failed: {ex.Message}");
        }

        sw.Stop();

        if (errors.Count > 0)
        {
            return new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} validation error(s)", sw.Elapsed,
                string.Join("\n", errors));
        }

        return new TestResult(true, TestName, PluginName, Category,
            "Discovery endpoint responding with valid structure",
            sw.Elapsed, null);
    }
}
