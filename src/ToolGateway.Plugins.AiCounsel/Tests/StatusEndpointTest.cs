using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.AiCounsel.Tests;

/// <summary>
/// Smoke test that hits the /api/ai-counsel/status endpoint and validates the response shape.
/// </summary>
public sealed class StatusEndpointTest : IPluginTest<AiCounselPlugin>
{
    private readonly IHttpClientFactory _httpClientFactory;

    public StatusEndpointTest(IHttpClientFactory httpClientFactory) => _httpClientFactory = httpClientFactory;

    public string TestName => "status-endpoint";
    public string Description => "Verifies GET /api/ai-counsel/status returns valid JSON with expected fields";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "ai-counsel";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);
            var response = await client.GetAsync("/api/ai-counsel/status", ct);
            sw.Stop();

            if (!response.IsSuccessStatusCode)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    $"Status endpoint returned {(int)response.StatusCode}", sw.Elapsed, null);
            }

            var json = await response.Content.ReadFromJsonAsync<JsonElement>(ct);

            var hasInstalled = json.TryGetProperty("installed", out _);
            var hasZeroRouter = json.TryGetProperty("zeroRouterAvailable", out _);
            var hasModel = json.TryGetProperty("defaultModel", out _);

            if (!hasInstalled || !hasZeroRouter || !hasModel)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    "Response missing expected fields (installed, zeroRouterAvailable, defaultModel)",
                    sw.Elapsed, null);
            }

            return new TestResult(true, TestName, PluginName, Category,
                "Status endpoint returns valid response with all expected fields",
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Status endpoint test failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
