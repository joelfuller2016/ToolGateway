using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Data;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Integration test that exercises the /api/local-apps REST endpoints.
/// Creates a temporary app entry via POST, reads it, then deletes it.
/// </summary>
public sealed class LocalAppApiEndpointTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IConfiguration _configuration;
    private readonly IHttpClientFactory _httpClientFactory;

    public LocalAppApiEndpointTest(IConfiguration configuration, IHttpClientFactory httpClientFactory) =>
        (_configuration, _httpClientFactory) = (configuration, httpClientFactory);

    public string TestName => "local-app-api-endpoints";
    public string Description => "Tests POST, GET, DELETE /api/local-apps with a temporary test entry";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "local-apps";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var baseUrl = GetBaseUrl();
        var testPath = $@"C:\__test_api_{Guid.NewGuid():N}__";
        int? createdId = null;

        using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);
        client.Timeout = TimeSpan.FromSeconds(10);

        try
        {
            // LIST — GET /api/local-apps
            var listResponse = await client.GetAsync($"{baseUrl}/api/local-apps", ct);
            if (!listResponse.IsSuccessStatusCode)
                errors.Add($"GET /api/local-apps returned {(int)listResponse.StatusCode}");

            // CREATE — POST /api/local-apps
            var payload = new
            {
                Name = "__test-api-app__",
                LocalPath = testPath,
                Description = "Temporary test app for API verification",
                AppType = "dotnet",
                LaunchCommand = "dotnet run",
                IsEnabled = true
            };

            var createResponse = await client.PostAsJsonAsync($"{baseUrl}/api/local-apps", payload, ct);
            if (!createResponse.IsSuccessStatusCode)
            {
                errors.Add($"POST /api/local-apps returned {(int)createResponse.StatusCode}");
            }
            else
            {
                var created = await createResponse.Content.ReadFromJsonAsync<LocalAppEntity>(ct);
                createdId = created?.Id;

                if (createdId is null or 0)
                    errors.Add("POST did not return a valid Id");
            }

            if (createdId is not null)
            {
                // READ — GET /api/local-apps/{id}
                var getResponse = await client.GetAsync($"{baseUrl}/api/local-apps/{createdId}", ct);
                if (!getResponse.IsSuccessStatusCode)
                    errors.Add($"GET /api/local-apps/{createdId} returned {(int)getResponse.StatusCode}");

                // DELETE — DELETE /api/local-apps/{id}
                var deleteResponse = await client.DeleteAsync($"{baseUrl}/api/local-apps/{createdId}", ct);
                if (!deleteResponse.IsSuccessStatusCode)
                    errors.Add($"DELETE /api/local-apps/{createdId} returned {(int)deleteResponse.StatusCode}");

                // VERIFY DELETED — should 404
                var verifyResponse = await client.GetAsync($"{baseUrl}/api/local-apps/{createdId}", ct);
                if (verifyResponse.StatusCode != HttpStatusCode.NotFound)
                    errors.Add($"After delete, GET returned {(int)verifyResponse.StatusCode} (expected 404)");

                createdId = null;
            }

            // VALIDATION — POST without required fields should fail
            var badPayload = new { Name = "", LocalPath = "" };
            var badResponse = await client.PostAsJsonAsync($"{baseUrl}/api/local-apps", badPayload, ct);
            if (badResponse.IsSuccessStatusCode)
                errors.Add("POST with empty Name/LocalPath should have returned 400");
        }
        catch (Exception ex)
        {
            errors.Add($"API test failed: {ex.Message}");
        }
        finally
        {
            // Cleanup attempt
            if (createdId is not null)
            {
                try { await client.DeleteAsync($"{baseUrl}/api/local-apps/{createdId}", ct); }
                catch { /* best effort */ }
            }
        }

        sw.Stop();

        if (errors.Count > 0)
        {
            return new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} API endpoint error(s)", sw.Elapsed,
                string.Join("\n", errors));
        }

        return new TestResult(true, TestName, PluginName, Category,
            "Local Apps API endpoints: list → create → read → delete → verify-deleted → validation all passed",
            sw.Elapsed, null);
    }

    private string GetBaseUrl()
    {
        var urls = _configuration["urls"] ?? "http://localhost:5234";
        return urls.Split(';').First().Trim().TrimEnd('/');
    }
}
