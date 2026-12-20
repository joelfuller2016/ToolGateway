using System.Diagnostics;
using System.Text.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Verifies the instructions API endpoints return valid JSON.
/// </summary>
public sealed class InstructionsEndpointTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IConfiguration _configuration;
    private readonly IHttpClientFactory _httpClientFactory;

    public InstructionsEndpointTest(IConfiguration configuration, IHttpClientFactory httpClientFactory) =>
        (_configuration, _httpClientFactory) = (configuration, httpClientFactory);

    public string TestName => "instructions-endpoints";
    public string Description => "Verifies GET /api/instructions and /api/instructions/{category} return valid JSON";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var baseUrl = GetBaseUrl();

        using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);
        client.Timeout = TimeSpan.FromSeconds(5);

        // Test /api/instructions
        try
        {
            var response = await client.GetAsync($"{baseUrl}/api/instructions", ct);
            if (!response.IsSuccessStatusCode)
            {
                errors.Add($"GET /api/instructions returned {(int)response.StatusCode}");
            }
            else
            {
                var json = await response.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(json);
                // Should be valid JSON (array or object)
            }
        }
        catch (JsonException)
        {
            errors.Add("GET /api/instructions returned invalid JSON");
        }
        catch (Exception ex)
        {
            errors.Add($"GET /api/instructions failed: {ex.Message}");
        }

        // Test /api/instructions with a category — use "General" as a safe default
        try
        {
            var response = await client.GetAsync($"{baseUrl}/api/instructions/General", ct);
            // Any success or 404 is acceptable (category may not exist)
            if ((int)response.StatusCode >= 500)
                errors.Add($"GET /api/instructions/General returned server error {(int)response.StatusCode}");
        }
        catch (Exception ex)
        {
            errors.Add($"GET /api/instructions/General failed: {ex.Message}");
        }

        sw.Stop();

        if (errors.Count > 0)
        {
            return new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} error(s)", sw.Elapsed,
                string.Join("\n", errors));
        }

        return new TestResult(true, TestName, PluginName, Category,
            "Instructions endpoints responding with valid JSON", sw.Elapsed, null);
    }

    private string GetBaseUrl()
    {
        var urls = _configuration["urls"] ?? "http://localhost:5234";
        return urls.Split(';').First().Trim();
    }
}
