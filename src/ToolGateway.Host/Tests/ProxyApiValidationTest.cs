using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Tests POST /api/proxy/apis validation logic:
/// - Invalid BaseUrl (not http/https) returns error
/// - Empty name returns error
/// - Valid config succeeds
/// </summary>
public sealed class ProxyApiValidationTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IConfiguration _configuration;
    private readonly IHttpClientFactory _httpClientFactory;

    public ProxyApiValidationTest(IConfiguration configuration, IHttpClientFactory httpClientFactory) =>
        (_configuration, _httpClientFactory) = (configuration, httpClientFactory);

    public string TestName => "proxy-api-validation";
    public string Description => "Tests POST /api/proxy/apis rejects invalid BaseUrl/Name and accepts valid configs";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var baseUrl = GetBaseUrl();
        var createdApis = new List<string>();

        using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);
        client.Timeout = TimeSpan.FromSeconds(5);

        try
        {
            // --- Test 1: Invalid BaseUrl (not http/https) should return 400 ---
            var invalidUrlPayload = new
            {
                Name = $"__valtest-bad-url-{Guid.NewGuid():N}__",
                BaseUrl = "ftp://not-valid.example.com",
                Description = "Test: invalid URL scheme",
                Enabled = false,
                TimeoutSeconds = 10,
                DefaultHeaders = new Dictionary<string, string>()
            };

            var invalidUrlResponse = await client.PostAsJsonAsync($"{baseUrl}/api/proxy/apis", invalidUrlPayload, ct);
            if (invalidUrlResponse.StatusCode != HttpStatusCode.BadRequest)
            {
                errors.Add($"Invalid BaseUrl (ftp://) returned {(int)invalidUrlResponse.StatusCode} (expected 400)");
                // If it was accidentally created, track for cleanup
                if (invalidUrlResponse.IsSuccessStatusCode)
                    createdApis.Add(invalidUrlPayload.Name);
            }

            // --- Test 2: Empty BaseUrl should return 400 ---
            var emptyUrlPayload = new
            {
                Name = $"__valtest-empty-url-{Guid.NewGuid():N}__",
                BaseUrl = "",
                Description = "Test: empty URL",
                Enabled = false,
                TimeoutSeconds = 10,
                DefaultHeaders = new Dictionary<string, string>()
            };

            var emptyUrlResponse = await client.PostAsJsonAsync($"{baseUrl}/api/proxy/apis", emptyUrlPayload, ct);
            if (emptyUrlResponse.StatusCode != HttpStatusCode.BadRequest)
            {
                errors.Add($"Empty BaseUrl returned {(int)emptyUrlResponse.StatusCode} (expected 400)");
                if (emptyUrlResponse.IsSuccessStatusCode)
                    createdApis.Add(emptyUrlPayload.Name);
            }

            // --- Test 3: Empty name should return 400 ---
            var emptyNamePayload = new
            {
                Name = "",
                BaseUrl = "http://localhost:9999",
                Description = "Test: empty name",
                Enabled = false,
                TimeoutSeconds = 10,
                DefaultHeaders = new Dictionary<string, string>()
            };

            var emptyNameResponse = await client.PostAsJsonAsync($"{baseUrl}/api/proxy/apis", emptyNamePayload, ct);
            if (emptyNameResponse.StatusCode != HttpStatusCode.BadRequest)
            {
                errors.Add($"Empty Name returned {(int)emptyNameResponse.StatusCode} (expected 400)");
                if (emptyNameResponse.IsSuccessStatusCode)
                    createdApis.Add(emptyNamePayload.Name);
            }

            // --- Test 4: Whitespace-only name should return 400 ---
            var whitespaceNamePayload = new
            {
                Name = "   ",
                BaseUrl = "http://localhost:9999",
                Description = "Test: whitespace-only name",
                Enabled = false,
                TimeoutSeconds = 10,
                DefaultHeaders = new Dictionary<string, string>()
            };

            var whitespaceResponse = await client.PostAsJsonAsync($"{baseUrl}/api/proxy/apis", whitespaceNamePayload, ct);
            if (whitespaceResponse.StatusCode != HttpStatusCode.BadRequest)
            {
                errors.Add($"Whitespace-only Name returned {(int)whitespaceResponse.StatusCode} (expected 400)");
                if (whitespaceResponse.IsSuccessStatusCode)
                    createdApis.Add(whitespaceNamePayload.Name);
            }

            // --- Test 5: Valid config should succeed (200) ---
            var validApiName = $"__valtest-valid-{Guid.NewGuid():N}__";
            var validPayload = new
            {
                Name = validApiName,
                BaseUrl = "http://localhost:19999",
                Description = "Test: valid config for validation test",
                Enabled = false,
                TimeoutSeconds = 15,
                DefaultHeaders = new Dictionary<string, string>()
            };

            var validResponse = await client.PostAsJsonAsync($"{baseUrl}/api/proxy/apis", validPayload, ct);
            if (!validResponse.IsSuccessStatusCode)
            {
                errors.Add($"Valid config returned {(int)validResponse.StatusCode} (expected 200)");
            }
            else
            {
                createdApis.Add(validApiName);
            }

            // --- Test 6: Valid HTTPS BaseUrl should also succeed ---
            var httpsApiName = $"__valtest-https-{Guid.NewGuid():N}__";
            var httpsPayload = new
            {
                Name = httpsApiName,
                BaseUrl = "https://example.com",
                Description = "Test: valid HTTPS config",
                Enabled = false,
                TimeoutSeconds = 10,
                DefaultHeaders = new Dictionary<string, string>()
            };

            var httpsResponse = await client.PostAsJsonAsync($"{baseUrl}/api/proxy/apis", httpsPayload, ct);
            if (!httpsResponse.IsSuccessStatusCode)
            {
                errors.Add($"Valid HTTPS config returned {(int)httpsResponse.StatusCode} (expected 200)");
            }
            else
            {
                createdApis.Add(httpsApiName);
            }
        }
        catch (Exception ex)
        {
            errors.Add($"Validation test failed: {ex.Message}");
        }
        finally
        {
            // Cleanup: remove any API entries we created
            foreach (var name in createdApis)
            {
                try { await client.DeleteAsync($"{baseUrl}/api/proxy/apis/{name}", ct); }
                catch { /* best effort */ }
            }
        }

        sw.Stop();

        if (errors.Count > 0)
        {
            return new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} validation error(s)", sw.Elapsed,
                string.Join("\n", errors));
        }

        return new TestResult(true, TestName, PluginName, Category,
            "All validation rules enforced: invalid URL rejected, empty name rejected, valid configs accepted",
            sw.Elapsed, null);
    }

    private string GetBaseUrl()
    {
        var urls = _configuration["urls"] ?? "http://localhost:5234";
        return urls.Split(';').First().Trim();
    }
}
