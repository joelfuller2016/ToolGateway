using System.Diagnostics;
using System.Net;
using System.Text.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Enables the MCP endpoint with a random key in an isolated in-process gateway and checks the bearer
/// check, the initialize handshake, the exact tool list and a gateway_status call.
/// </summary>
public sealed class McpEndpointAuthTest : IPluginTest<ProxyGatewayMarker>
{
    private static readonly string[] ExpectedTools = ["gateway_instructions", "gateway_plugins", "gateway_status"];

    private readonly IPluginManager _pluginManager;
    private readonly InstructionService _instructions;

    public McpEndpointAuthTest(IPluginManager pluginManager, InstructionService instructions)
    {
        _pluginManager = pluginManager;
        _instructions = instructions;
    }

    public string TestName => "mcp-endpoint-auth";
    public string Description => "Enables /mcp with a key in an isolated gateway: 401 without the key, with a wrong key or under another scheme; with the key, initialize, exactly three read-only tools and gateway_status";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var apiKey = McpTestSupport.NewApiKey();

        try
        {
            await using var gateway = await IsolatedMcpGateway.StartAsync(
                McpTestSupport.ConfigWithKey(apiKey), _pluginManager, _instructions, ct);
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
                    errors.Add($"POST /mcp with the key returned {(int)accepted.StatusCode}, expected 200");
            }

            // A real MCP client with the key: initialize, tools/list, tools/call.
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
            "MCP endpoint: 401 without the key, a wrong key or another scheme; with the key, initialize, exactly three read-only tools and gateway_status",
            sw.Elapsed, null);
    }
}
