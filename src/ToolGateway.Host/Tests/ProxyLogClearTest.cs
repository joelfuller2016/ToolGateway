using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Verifies DELETE /api/proxy/logs clears the log store.
/// </summary>
public sealed class ProxyLogClearTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IConfiguration _configuration;
    private readonly ProxyLogService _logService;
    private readonly IHttpClientFactory _httpClientFactory;

    public ProxyLogClearTest(IConfiguration configuration, ProxyLogService logService, IHttpClientFactory httpClientFactory)
    {
        _configuration = configuration;
        _logService = logService;
        _httpClientFactory = httpClientFactory;
    }

    public string TestName => "proxy-log-clear";
    public string Description => "Verifies DELETE /api/proxy/logs clears all log entries";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var baseUrl = GetBaseUrl();

        using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);
        client.Timeout = TimeSpan.FromSeconds(5);

        try
        {
            // Add a test log entry to ensure there's something to clear
            _logService.Add(new ProxyLogEntry
            {
                ApiName = "__test__",
                Method = "GET",
                RequestUrl = "/test",
                StatusCode = 200,
                DurationMs = 1
            });

            var beforeCount = _logService.GetAll().Count;
            if (beforeCount == 0)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "Failed to add test log entry", sw.Elapsed, null);
            }

            // Clear via API
            var response = await client.DeleteAsync($"{baseUrl}/api/proxy/logs", ct);
            if (!response.IsSuccessStatusCode)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"DELETE /api/proxy/logs returned {(int)response.StatusCode}", sw.Elapsed, null);
            }

            var afterCount = _logService.GetAll().Count;
            sw.Stop();

            if (afterCount > 0)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    $"Logs not cleared: {afterCount} entries remain after DELETE", sw.Elapsed, null);
            }

            return new TestResult(true, TestName, PluginName, Category,
                $"Log clear verified: {beforeCount} entries → 0 after DELETE",
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Log clear test failed: {ex.Message}", sw.Elapsed, ex.Message);
        }
    }

    private string GetBaseUrl()
    {
        var urls = _configuration["urls"] ?? "http://localhost:5234";
        return urls.Split(';').First().Trim();
    }
}
