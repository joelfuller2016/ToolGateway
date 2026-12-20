using System.Diagnostics;
using System.Net.Http.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;


/// <summary>
/// Integration test for the POST /api/local-apps/scan endpoint.
/// Creates a temporary directory structure with git repos and verifies
/// the API correctly discovers them.
/// </summary>
public sealed class AppScannerApiEndpointTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IConfiguration _configuration;
    private readonly IHttpClientFactory _httpClientFactory;

    public AppScannerApiEndpointTest(IConfiguration configuration, IHttpClientFactory httpClientFactory) =>
        (_configuration, _httpClientFactory) = (configuration, httpClientFactory);

    public string TestName => "app-scanner-api-endpoint";
    public string Description => "Tests POST /api/local-apps/scan with a temporary folder structure";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "local-apps";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var baseUrl = GetBaseUrl();
        var rootDir = Path.Combine(Path.GetTempPath(), $"tg-scan-api-test-{Guid.NewGuid():N}");

        using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);
        client.Timeout = TimeSpan.FromSeconds(15);

        try
        {
            // Create test structure
            Directory.CreateDirectory(rootDir);
            var appDir = Path.Combine(rootDir, "test-node-app");
            Directory.CreateDirectory(appDir);
            Directory.CreateDirectory(Path.Combine(appDir, ".git"));
            File.WriteAllText(Path.Combine(appDir, "package.json"), "{}");

            // Call scan endpoint
            var scanPayload = new { FolderPath = rootDir };
            var response = await client.PostAsJsonAsync($"{baseUrl}/api/local-apps/scan", scanPayload, ct);

            if (!response.IsSuccessStatusCode)
            {
                errors.Add($"POST /api/local-apps/scan returned {(int)response.StatusCode}");
            }
            else
            {
                var results = await response.Content.ReadFromJsonAsync<List<ScannedApp>>(ct);
                if (results is null || results.Count == 0)
                    errors.Add("Scan returned no results for folder with a git repo");
                else if (results.Count != 1)
                    errors.Add($"Expected 1 scanned app, got {results.Count}");
                else
                {
                    if (results[0].Name != "test-node-app")
                        errors.Add($"Expected name 'test-node-app', got '{results[0].Name}'");
                    if (results[0].AppType != "node")
                        errors.Add($"Expected type 'node', got '{results[0].AppType}'");
                }
            }

            // Bad request — empty folder path
            var badPayload = new { FolderPath = "" };
            var badResponse = await client.PostAsJsonAsync($"{baseUrl}/api/local-apps/scan", badPayload, ct);
            if (badResponse.IsSuccessStatusCode)
                errors.Add("POST /api/local-apps/scan with empty FolderPath should return 400");
        }
        catch (Exception ex)
        {
            errors.Add($"Scan API test failed: {ex.Message}");
        }
        finally
        {
            try { Directory.Delete(rootDir, recursive: true); }
            catch { /* best effort */ }
        }

        sw.Stop();

        if (errors.Count > 0)
        {
            return new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} scan API error(s)", sw.Elapsed,
                string.Join("\n", errors));
        }

        return new TestResult(true, TestName, PluginName, Category,
            "Scan API endpoint correctly discovers apps in test folder",
            sw.Elapsed, null);
    }

    private string GetBaseUrl()
    {
        var urls = _configuration["urls"] ?? "http://localhost:5234";
        return urls.Split(';').First().Trim().TrimEnd('/');
    }
}
