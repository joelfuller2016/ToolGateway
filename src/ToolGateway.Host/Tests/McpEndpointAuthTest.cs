using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Enables the MCP endpoint with a random key in an isolated in-process gateway that runs gateway authentication with
/// no loopback trust, as an exposed host does. The MCP key alone must open /mcp, with no gateway credential: the
/// endpoint is exempt from the default authorization policy because its key is checked first. Without the key, with a
/// wrong one or under another scheme, /mcp answers 401; the key opens no other route, and no other route is exempt.
/// </summary>
public sealed class McpEndpointAuthTest : IPluginTest<ProxyGatewayMarker>
{
    private const string OtherRoute = "/api/plugins";
    private static readonly string[] ExpectedTools = ["gateway_instructions", "gateway_plugins", "gateway_status"];

    private readonly IPluginManager _pluginManager;
    private readonly InstructionService _instructions;

    public McpEndpointAuthTest(IPluginManager pluginManager, InstructionService instructions)
    {
        _pluginManager = pluginManager;
        _instructions = instructions;
    }

    public string TestName => "mcp-endpoint-auth";
    public string Description => "With gateway authentication on and no loopback trust, the MCP key alone opens /mcp (initialize, exactly three read-only tools, gateway_status); no key, a wrong key or another scheme get 401; the key opens no other route and only /mcp is exempt";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var apiKey = McpTestSupport.NewApiKey();

        try
        {
            // A stand-in for every other route: no metadata, so the default policy applies, as to /api/plugins.
            await using var gateway = await IsolatedMcpGateway.StartAsync(IsolatedMcpGateway.Settings(apiKey),
                _pluginManager, _instructions, ct, mapRoutes: app => app.MapGet(OtherRoute, () => Results.Ok()));
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

            // The same initialize request, without a usable key and then with it.
            foreach (var (label, authorization) in new (string, string?)[]
                     {
                         ("no Authorization header", null),
                         ("a wrong bearer key", $"Bearer {McpTestSupport.NewApiKey()}"),
                         ("the key under the Basic scheme", $"Basic {apiKey}")
                     })
            {
                using var rejected = await McpTestSupport.PostInitializeAsync(http, gateway.Endpoint, authorization, ct);
                if (rejected.StatusCode != HttpStatusCode.Unauthorized)
                    errors.Add($"POST /mcp with {label} returned {(int)rejected.StatusCode}, expected 401");
                else if (!rejected.Headers.WwwAuthenticate.Any(h => h.Scheme == "Bearer"))
                    errors.Add($"The 401 for {label} has no 'WWW-Authenticate: Bearer' header");
            }

            using (var accepted = await McpTestSupport.PostInitializeAsync(http, gateway.Endpoint, $"Bearer {apiKey}", ct))
            {
                if (accepted.StatusCode != HttpStatusCode.OK)
                    errors.Add($"POST /mcp with the MCP key and no gateway credential returned {(int)accepted.StatusCode}, expected 200");
            }

            // The MCP key is no gateway credential: the other route still needs one.
            using (var request = new HttpRequestMessage(HttpMethod.Get, new Uri(gateway.BaseAddress, OtherRoute.TrimStart('/'))))
            {
                request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {apiKey}");
                using var other = await http.SendAsync(request, ct);
                if (other.StatusCode != HttpStatusCode.Unauthorized)
                    errors.Add($"GET {OtherRoute} with the MCP key returned {(int)other.StatusCode}, expected 401");
            }

            // Only the MCP route is exempt from authorization.
            var exempt = gateway.Routes.Where(r => r.Metadata.GetMetadata<IAllowAnonymous>() is not null).ToList();
            if (exempt.Count == 0)
                errors.Add("No route is exempt from authorization; /mcp should be");
            foreach (var route in exempt.Where(r => !McpTestSupport.IsMcpRoute(r)))
                errors.Add($"Route {route.RoutePattern.RawText} is exempt from authorization; only /mcp should be");

            // A real MCP client with the key alone: initialize, tools/list, tools/call.
            await using var client = await gateway.ConnectAsync(apiKey, ct);

            var tools = await client.ListToolsAsync(cancellationToken: ct);
            var names = tools.Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            if (!names.SequenceEqual(ExpectedTools))
                errors.Add($"tools/list returned [{string.Join(", ", names)}], expected [{string.Join(", ", ExpectedTools)}]");
            foreach (var tool in tools.Where(t => t.ProtocolTool.Annotations?.ReadOnlyHint != true))
                errors.Add($"Tool {tool.Name} is not annotated read-only");

            var status = await client.CallToolAsync("gateway_status", cancellationToken: ct);
            using var statusJson = McpTestSupport.ParseSuccess(status, "gateway_status", errors);
            if (statusJson is not null)
            {
                var registered = _pluginManager.GetRegisteredPlugins().Count;
                if (!McpTestSupport.TryGetProperty(statusJson.RootElement, "registered_plugins", out var count)
                    || count.ValueKind != JsonValueKind.Number || count.GetInt32() != registered)
                    errors.Add($"gateway_status did not report registered_plugins = {registered}");
                if (!McpTestSupport.TryGetProperty(statusJson.RootElement, "status", out var state)
                    || state.ValueKind != JsonValueKind.String || state.GetString() != "running")
                    errors.Add("gateway_status did not report status = running");
            }
        }
        catch (Exception ex)
        {
            errors.Add($"MCP endpoint check failed: {ex.GetType().Name}: {ex.Message}");
        }

        sw.Stop();

        if (errors.Count > 0)
        {
            return new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} MCP endpoint error(s)", sw.Elapsed, string.Join("\n", errors));
        }

        return new TestResult(true, TestName, PluginName, Category,
            "With gateway authentication on and no loopback trust, the MCP key alone opens /mcp (initialize, three read-only tools, gateway_status); no key, a wrong key or another scheme get 401; the key opens no other route, and only /mcp is exempt",
            sw.Elapsed, null);
    }
}
