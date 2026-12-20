using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

/// <summary>
/// Smoke test that verifies ZeroRouter is reachable by checking the status endpoint.
/// </summary>
public sealed class ZeroRouterReachableTest : IPluginTest<SelfImproverPlugin>
{
    private readonly IHttpClientFactory _httpClientFactory;

    public ZeroRouterReachableTest(IHttpClientFactory httpClientFactory) => _httpClientFactory = httpClientFactory;

    public string TestName => "zerorouter-reachable";
    public string Description => "Verifies that ZeroRouter is reachable via the self-improver status endpoint";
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

            if (!json.TryGetProperty("zeroRouterAvailable", out var available))
            {
                return new TestResult(false, TestName, PluginName, Category,
                    "Status response missing zeroRouterAvailable field", sw.Elapsed, null);
            }

            var isAvailable = available.GetBoolean();

            return new TestResult(
                isAvailable,
                TestName,
                PluginName,
                Category,
                isAvailable ? "ZeroRouter is reachable" : "ZeroRouter is not reachable — check that ZeroRouter is running",
                sw.Elapsed,
                null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"ZeroRouter reachability check failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
