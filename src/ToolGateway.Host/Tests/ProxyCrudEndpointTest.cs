using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Tests the proxy API CRUD operations: create, read, and delete.
/// Uses a temporary test API entry that is cleaned up after the test.
/// </summary>
public sealed class ProxyCrudEndpointTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IConfiguration _configuration;
    private readonly IHttpClientFactory _httpClientFactory;

    public ProxyCrudEndpointTest(IConfiguration configuration, IHttpClientFactory httpClientFactory) =>
        (_configuration, _httpClientFactory) = (configuration, httpClientFactory);

    public string TestName => "proxy-crud-endpoints";
    public string Description => "Tests POST, GET, DELETE /api/proxy/apis with a temporary test entry";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var baseUrl = GetBaseUrl();
        var testApiName = $"__test-{Guid.NewGuid():N}__";

        using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);
        client.Timeout = TimeSpan.FromSeconds(5);

        try
        {
            // CREATE — POST /api/proxy/apis
            var payload = new
            {
                Name = testApiName,
                BaseUrl = "http://localhost:19999",
                Description = "Temporary test API for CRUD verification",
                Enabled = false,
                TimeoutSeconds = 10,
                DefaultHeaders = new Dictionary<string, string>()
            };

            var createResponse = await client.PostAsJsonAsync($"{baseUrl}/api/proxy/apis", payload, ct);
            if (!createResponse.IsSuccessStatusCode)
                errors.Add($"POST /api/proxy/apis returned {(int)createResponse.StatusCode}");

            // READ — GET /api/proxy/apis/{name}
            var getResponse = await client.GetAsync($"{baseUrl}/api/proxy/apis/{testApiName}", ct);
            if (!getResponse.IsSuccessStatusCode)
                errors.Add($"GET /api/proxy/apis/{testApiName} returned {(int)getResponse.StatusCode}");

            // DELETE — DELETE /api/proxy/apis/{name}
            var deleteResponse = await client.DeleteAsync($"{baseUrl}/api/proxy/apis/{testApiName}", ct);
            if (!deleteResponse.IsSuccessStatusCode)
                errors.Add($"DELETE /api/proxy/apis/{testApiName} returned {(int)deleteResponse.StatusCode}");

            // VERIFY DELETED — should 404
            var verifyResponse = await client.GetAsync($"{baseUrl}/api/proxy/apis/{testApiName}", ct);
            if (verifyResponse.StatusCode != HttpStatusCode.NotFound)
                errors.Add($"After delete, GET returned {(int)verifyResponse.StatusCode} (expected 404)");
        }
        catch (Exception ex)
        {
            errors.Add($"CRUD test failed: {ex.Message}");

            // Cleanup attempt
            try { await client.DeleteAsync($"{baseUrl}/api/proxy/apis/{testApiName}", ct); }
            catch { /* best effort */ }
        }

        sw.Stop();

        if (errors.Count > 0)
        {
            return new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} CRUD error(s)", sw.Elapsed,
                string.Join("\n", errors));
        }

        return new TestResult(true, TestName, PluginName, Category,
            "Proxy CRUD cycle passed: create → read → delete → verify-deleted",
            sw.Elapsed, null);
    }

    private string GetBaseUrl()
    {
        var urls = _configuration["urls"] ?? "http://localhost:5234";
        return urls.Split(';').First().Trim();
    }
}
