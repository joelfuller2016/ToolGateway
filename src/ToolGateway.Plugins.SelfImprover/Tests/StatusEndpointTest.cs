using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

/// <summary>
/// Smoke test that hits the /api/self-improver/status endpoint and validates the response shape.
/// </summary>
public sealed class StatusEndpointTest : IPluginTest<SelfImproverPlugin>
{
    private readonly IHttpClientFactory _httpClientFactory;

    public StatusEndpointTest(IHttpClientFactory httpClientFactory) => _httpClientFactory = httpClientFactory;

    public string TestName => "status-endpoint";
    public string Description => "Verifies GET /api/self-improver/status returns valid JSON with expected fields";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "self-improver";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);
            var response = await client.GetAsync("/api/self-improver/status", ct);
            sw.Stop();

            if (!response.IsSuccessStatusCode)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    $"Status endpoint returned {(int)response.StatusCode}", sw.Elapsed, null);
            }

            var json = await response.Content.ReadFromJsonAsync<JsonElement>(ct);

            var hasZeroRouter = json.TryGetProperty("zeroRouterAvailable", out _);
            var hasDefaultModel = json.TryGetProperty("defaultModel", out _);
            var hasStats = json.TryGetProperty("stats", out var stats);

            if (!hasZeroRouter || !hasDefaultModel || !hasStats)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    "Response missing expected fields (zeroRouterAvailable, defaultModel, stats)",
                    sw.Elapsed, null);
            }

            // Validate stats object has expected sub-fields
            var hasTotalLogs = stats.TryGetProperty("totalLogs", out _);
            var hasTotalSkills = stats.TryGetProperty("totalSkills", out _);

            if (!hasTotalLogs || !hasTotalSkills)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    "Stats object missing expected fields (totalLogs, totalSkills)",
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
