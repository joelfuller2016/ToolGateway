using System.Diagnostics;
using System.Net;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Checks /mcp on this running host. With no Mcp:ApiKey setting, no route is mapped under /mcp and a POST there
/// does not succeed. Its status depends on the host's other settings: 404, 405 in Development (the GET-only
/// static-asset fallback route matches every path), or gateway authentication's 401 without loopback trust.
/// With the setting, the route exists and a wrong key gets the MCP key check's 401.
/// </summary>
public sealed class McpEndpointOffByDefaultTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IConfiguration _configuration;
    private readonly EndpointDataSource _endpoints;

    public McpEndpointOffByDefaultTest(IConfiguration configuration, EndpointDataSource endpoints)
    {
        _configuration = configuration;
        _endpoints = endpoints;
    }

    public string TestName => "mcp-endpoint-off-by-default";
    public string Description => "Verifies this host maps no route under /mcp and gives no MCP answer when Mcp:ApiKey is not set, and answers a wrong key with 401 when it is";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var setting = GatewayMcpEndpoint.ApiKeySetting;
        var keySet = _configuration[setting] is not null;
        var mcpRoutes = _endpoints.Endpoints.OfType<RouteEndpoint>().Count(McpTestSupport.IsMcpRoute);
        var endpoint = new Uri($"{GetBaseUrl().TrimEnd('/')}{GatewayMcpEndpoint.Route}");

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        try
        {
            // A bearer value nobody configured: it must not get an MCP answer either way.
            using var response = await McpTestSupport.PostInitializeAsync(
                http, endpoint, $"Bearer {McpTestSupport.NewApiKey()}", ct);
            sw.Stop();

            var code = (int)response.StatusCode;
            var challenged = response.Headers.WwwAuthenticate.Any(h => h.Scheme == "Bearer");
            var failure = keySet switch
            {
                false when mcpRoutes > 0 =>
                    $"{setting} is not set on this host, but {mcpRoutes} route(s) are mapped under /mcp",
                false when response.IsSuccessStatusCode =>
                    $"{setting} is not set on this host, but POST /mcp returned {code}",
                true when mcpRoutes == 0 =>
                    $"{setting} is set on this host, but no route is mapped under /mcp",
                true when response.StatusCode != HttpStatusCode.Unauthorized || !challenged =>
                    $"{setting} is set on this host, but POST /mcp with a wrong key returned {code}, expected 401 with a Bearer challenge",
                _ => null
            };

            if (failure is not null)
                return new TestResult(false, TestName, PluginName, Category, failure, sw.Elapsed, null);

            return new TestResult(true, TestName, PluginName, Category,
                keySet
                    ? $"{setting} is set on this host: /mcp is mapped and a wrong key gets 401"
                    : $"{setting} is not set on this host: no route under /mcp, and POST /mcp got {code}",
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"POST /mcp failed: {ex.Message}", sw.Elapsed, ex.Message);
        }
    }

    private string GetBaseUrl()
    {
        var urls = _configuration["urls"] ?? "http://localhost:5234";
        return urls.Split(';').First().Trim();
    }
}
