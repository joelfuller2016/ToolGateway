using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Verifies the proxy returns 404 for unconfigured API names.
/// </summary>
public sealed class ProxyUnconfiguredApiTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IConfiguration _configuration;
    private readonly IHttpClientFactory _httpClientFactory;

    public ProxyUnconfiguredApiTest(IConfiguration configuration, IHttpClientFactory httpClientFactory) =>
        (_configuration, _httpClientFactory) = (configuration, httpClientFactory);

    public string TestName => "proxy-unconfigured-404";
    public string Description => "Verifies proxy returns 404 JSON error for unconfigured API names";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "proxy";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        var urls = _configuration["urls"] ?? "http://localhost:5234";
        var baseUrl = urls.Split(';').First().Trim();

        using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);
        client.Timeout = TimeSpan.FromSeconds(5);

        try
        {
            var response = await client.GetAsync($"{baseUrl}/proxy/__nonexistent__/test", ct);
            sw.Stop();

            if ((int)response.StatusCode == 404)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                if (body.Contains("not configured", StringComparison.OrdinalIgnoreCase))
                {
                    return new TestResult(true, TestName, PluginName, Category,
                        "Unconfigured API correctly returns 404 with error message",
                        sw.Elapsed, null);
                }

                return new TestResult(false, TestName, PluginName, Category,
                    "Got 404 but response body missing 'not configured' message",
                    sw.Elapsed, body);
            }

            return new TestResult(false, TestName, PluginName, Category,
                $"Expected 404 but got {(int)response.StatusCode}",
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Request failed: {ex.Message}", sw.Elapsed, ex.Message);
        }
    }
}
