using System.Diagnostics;
using System.Text.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// End-to-end test that sends a request through the proxy and verifies logging captured it.
/// </summary>
public sealed class ProxyPassThroughTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly ProxyApiRegistry _registry;
    private readonly ProxyLogService _logService;
    private readonly IConfiguration _configuration;
    private readonly IHttpClientFactory _httpClientFactory;

    public ProxyPassThroughTest(
        ProxyApiRegistry registry,
        ProxyLogService logService,
        IConfiguration configuration,
        IHttpClientFactory httpClientFactory)
    {
        _registry = registry;
        _logService = logService;
        _configuration = configuration;
        _httpClientFactory = httpClientFactory;
    }

    public string TestName => "proxy-pass-through";
    public string Description => "Sends a request through the proxy and verifies it was logged";
    public TestCategory Category => TestCategory.EndToEnd;
    public string PluginName => "proxy";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        var apis = _registry.GetAll().Where(a => a.Enabled).ToList();
        if (apis.Count == 0)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                "No enabled proxy APIs to test", sw.Elapsed, null);
        }

        var api = apis[0];
        var urls = _configuration["urls"] ?? "http://localhost:5234";
        var baseUrl = urls.Split(';').First().Trim();
        var proxyUrl = $"{baseUrl}/proxy/{api.Name}/";

        var countBefore = _logService.Count;

        using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);
        client.Timeout = TimeSpan.FromSeconds(10);

        try
        {
            // Make a request through the proxy
            var response = await client.GetAsync(proxyUrl, ct);

            // Check that a log entry was created
            var countAfter = _logService.Count;
            if (countAfter <= countBefore)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Request sent to {proxyUrl} but no log entry was created",
                    sw.Elapsed, $"Status: {(int)response.StatusCode}, Log count: {countBefore} -> {countAfter}");
            }

            // Verify the latest log entry matches
            var logs = _logService.GetByApi(api.Name);
            var latest = logs.FirstOrDefault();
            if (latest is null)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "Log entry created but GetByApi returned nothing",
                    sw.Elapsed, null);
            }

            sw.Stop();
            return new TestResult(true, TestName, PluginName, Category,
                $"Proxy forwarded to {api.Name}, status {latest.StatusCode}, logged in {latest.DurationMs}ms",
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Proxy pass-through failed: {ex.Message}",
                sw.Elapsed, ex.Message);
        }
    }
}
