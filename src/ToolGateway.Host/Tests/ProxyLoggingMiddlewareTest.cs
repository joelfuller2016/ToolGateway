using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Tests that the proxy logging middleware captures request/response data
/// for every proxied request, recording method, URL, status code, and duration.
/// </summary>
public sealed class ProxyLoggingMiddlewareTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly ProxyLogService _logService;
    private readonly ProxyApiRegistry _registry;
    private readonly IConfiguration _configuration;
    private readonly IHttpClientFactory _httpClientFactory;

    public ProxyLoggingMiddlewareTest(
        ProxyLogService logService,
        ProxyApiRegistry registry,
        IConfiguration configuration,
        IHttpClientFactory httpClientFactory)
    {
        _logService = logService;
        _registry = registry;
        _configuration = configuration;
        _httpClientFactory = httpClientFactory;
    }

    public string TestName => "proxy-logging-middleware";
    public string Description => "Verifies proxy requests create log entries with method, URL, status code, and duration";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "proxy";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var baseUrl = GetBaseUrl();

        // We need at least one enabled API to proxy through.
        // If none exist, create a temporary one pointing at the gateway itself.
        var apis = _registry.GetAll().Where(a => a.Enabled).ToList();
        string? tempApiName = null;
        string targetApiName;

        if (apis.Count > 0)
        {
            targetApiName = apis[0].Name;
        }
        else
        {
            // Create a temporary API that points back to the gateway's own health endpoint
            tempApiName = $"__logtest-{Guid.NewGuid():N}__";
            await _registry.AddOrUpdateAsync(new ProxyApiConfig
            {
                Name = tempApiName,
                BaseUrl = baseUrl,
                Description = "Temporary API for logging middleware test",
                Enabled = true,
                TimeoutSeconds = 5
            });
            targetApiName = tempApiName;
        }

        using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);
        client.Timeout = TimeSpan.FromSeconds(10);

        try
        {
            // Record state before the request
            var countBefore = _logService.Count;

            // Send a GET request through the proxy
            var proxyUrl = $"{baseUrl}/proxy/{targetApiName}/health/live";
            var response = await client.GetAsync(proxyUrl, ct);

            // Check 1: A new log entry should have been created
            var countAfter = _logService.Count;
            if (countAfter <= countBefore)
            {
                errors.Add($"No log entry created after proxy request. Count before: {countBefore}, after: {countAfter}");
            }
            else
            {
                // Check 2: The latest log entry for this API should capture all expected fields
                var logs = _logService.GetByApi(targetApiName);
                var latest = logs.FirstOrDefault();

                if (latest is null)
                {
                    errors.Add("Log entry created but GetByApi returned no results for the target API");
                }
                else
                {
                    // Verify method is captured
                    if (string.IsNullOrEmpty(latest.Method))
                        errors.Add("Log entry has empty Method");
                    else if (latest.Method != "GET")
                        errors.Add($"Log entry Method expected 'GET', got '{latest.Method}'");

                    // Verify URL is captured (should contain the proxy path)
                    if (string.IsNullOrEmpty(latest.RequestUrl))
                        errors.Add("Log entry has empty RequestUrl");
                    else if (!latest.RequestUrl.Contains($"/proxy/{targetApiName}"))
                        errors.Add($"Log entry RequestUrl '{latest.RequestUrl}' does not contain expected proxy path");

                    // Verify status code is captured (any valid HTTP status)
                    if (latest.StatusCode < 100 || latest.StatusCode > 599)
                        errors.Add($"Log entry StatusCode {latest.StatusCode} is not a valid HTTP status code");

                    // Verify duration is captured (should be non-negative)
                    if (latest.DurationMs < 0)
                        errors.Add($"Log entry DurationMs {latest.DurationMs} is negative");

                    // Verify API name is captured
                    if (!latest.ApiName.Equals(targetApiName, StringComparison.OrdinalIgnoreCase))
                        errors.Add($"Log entry ApiName '{latest.ApiName}' does not match target '{targetApiName}'");

                    // Verify timestamp is recent (within last 30 seconds)
                    var age = DateTime.UtcNow - latest.Timestamp;
                    if (age.TotalSeconds > 30)
                        errors.Add($"Log entry Timestamp is {age.TotalSeconds:F1}s old (expected within 30s)");
                }
            }
        }
        catch (Exception ex)
        {
            errors.Add($"Logging middleware test failed: {ex.Message}");
        }
        finally
        {
            // Cleanup: remove temporary API if we created one
            if (tempApiName is not null)
            {
                try { await _registry.RemoveAsync(tempApiName); } catch { /* best effort */ }
            }
        }

        sw.Stop();

        if (errors.Count > 0)
        {
            return new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} logging middleware error(s)", sw.Elapsed,
                string.Join("\n", errors));
        }

        return new TestResult(true, TestName, PluginName, Category,
            "Proxy logging middleware correctly captures method, URL, status code, and duration",
            sw.Elapsed, null);
    }

    private string GetBaseUrl()
    {
        var urls = _configuration["urls"] ?? "http://localhost:5234";
        return urls.Split(';').First().Trim();
    }
}
