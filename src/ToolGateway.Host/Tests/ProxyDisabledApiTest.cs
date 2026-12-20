using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Verifies that requests to a disabled proxy API return 503 Service Unavailable.
/// Creates a temporary disabled API, tests it, then cleans up.
/// </summary>
public sealed class ProxyDisabledApiTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IHttpClientFactory _httpClientFactory;

    public ProxyDisabledApiTest(IHttpClientFactory httpClientFactory) => _httpClientFactory = httpClientFactory;

    public string TestName => "proxy-disabled-api-503";
    public string Description => "Verifies disabled proxy API returns 503 when accessed through /proxy/{name}";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var testApiName = $"__disabled-test-{Guid.NewGuid():N}__";

        using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);
        client.Timeout = TimeSpan.FromSeconds(5);

        try
        {
            // Create a disabled API
            var payload = new
            {
                Name = testApiName,
                BaseUrl = "http://localhost:19999",
                Description = "Temporary disabled API for 503 test",
                Enabled = false,
                TimeoutSeconds = 10,
                DefaultHeaders = new Dictionary<string, string>()
            };

            var createResponse = await client.PostAsJsonAsync("/api/proxy/apis", payload, ct);
            if (!createResponse.IsSuccessStatusCode)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Failed to create test API: {(int)createResponse.StatusCode}", sw.Elapsed, null);
            }

            // Access through proxy — should get 503
            var proxyResponse = await client.GetAsync($"/proxy/{testApiName}/test", ct);

            // Cleanup
            await client.DeleteAsync($"/api/proxy/apis/{testApiName}", ct);

            sw.Stop();

            if (proxyResponse.StatusCode != HttpStatusCode.ServiceUnavailable)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    $"Disabled API returned {(int)proxyResponse.StatusCode}, expected 503",
                    sw.Elapsed, null);
            }

            return new TestResult(true, TestName, PluginName, Category,
                "Disabled API correctly returns 503 Service Unavailable",
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            // Cleanup attempt
            try { await client.DeleteAsync($"/api/proxy/apis/{testApiName}", ct); }
            catch { /* best effort */ }

            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Disabled API test failed: {ex.Message}", sw.Elapsed, ex.Message);
        }
    }
}
