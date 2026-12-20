using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.AiCounsel.Tests;

/// <summary>
/// Smoke test that verifies the /api/ai-counsel/models endpoint returns valid model list.
/// </summary>
public sealed class ModelsEndpointTest : IPluginTest<AiCounselPlugin>
{
    private readonly IHttpClientFactory _httpClientFactory;

    public ModelsEndpointTest(IHttpClientFactory httpClientFactory) => _httpClientFactory = httpClientFactory;

    public string TestName => "models-endpoint";
    public string Description => "Verifies GET /api/ai-counsel/models returns a non-empty model list";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "ai-counsel";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);
            var response = await client.GetAsync("/api/ai-counsel/models", ct);
            sw.Stop();

            if ((int)response.StatusCode == 503)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    "ZeroRouter unavailable — models endpoint returned 503",
                    sw.Elapsed, null);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    $"Models endpoint returned {(int)response.StatusCode}", sw.Elapsed, null);
            }

            var json = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            var hasModels = json.TryGetProperty("models", out var models);

            if (!hasModels || models.GetArrayLength() == 0)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    "Response has no models", sw.Elapsed, null);
            }

            return new TestResult(true, TestName, PluginName, Category,
                $"Models endpoint returned {models.GetArrayLength()} models",
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Models endpoint test failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
