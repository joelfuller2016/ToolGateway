using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Routing.Patterns;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Checks /mcp on this running host. With no Mcp:ApiKey setting, no route is mapped under /mcp and a POST
/// there gets no MCP answer: 404, or 405 in Development, where the GET-only static-asset fallback route
/// matches every path. With the setting, the route exists and a wrong key gets 401.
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
        var segment = GatewayMcpEndpoint.Route.Trim('/');
        var mcpRoutes = _endpoints.Endpoints.OfType<RouteEndpoint>().Count(e =>
            e.RoutePattern.PathSegments.Count > 0
            && e.RoutePattern.PathSegments[0].Parts is [RoutePatternLiteralPart literal]
            && string.Equals(literal.Content, segment, StringComparison.OrdinalIgnoreCase));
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
                false when response.StatusCode is not (HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed) || challenged =>
                    $"{setting} is not set on this host, but POST /mcp returned {code}{(challenged ? " with a Bearer challenge" : "")}, expected 404 or 405",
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
                    : $"{setting} is not set on this host: no route under /mcp, and POST /mcp got {code} with no MCP answer",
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
