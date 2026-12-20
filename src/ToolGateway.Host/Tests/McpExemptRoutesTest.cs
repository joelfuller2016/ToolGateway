using System.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Reads this running host's route table. The routes exempt from the gateway's default authorization policy must be
/// exactly /health/live, which reveals only liveness, and /mcp when Mcp:ApiKey is set, whose own key guards it. Any
/// other exempt route fails the test.
/// </summary>
public sealed class McpExemptRoutesTest : IPluginTest<ProxyGatewayMarker>
{
    private const string Liveness = "/health/live";

    private readonly IConfiguration _configuration;
    private readonly EndpointDataSource _endpoints;

    public McpExemptRoutesTest(IConfiguration configuration, EndpointDataSource endpoints)
    {
        _configuration = configuration;
        _endpoints = endpoints;
    }

    public string TestName => "mcp-exempt-routes";
    public string Description => "Verifies the routes exempt from authorization on this host are exactly /health/live, plus /mcp when Mcp:ApiKey is set";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var mcpOn = _configuration[GatewayMcpEndpoint.ApiKeySetting] is not null;

        var exempt = _endpoints.Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .ToList();

        bool IsLiveness(RouteEndpoint e) =>
            string.Equals(e.RoutePattern.RawText?.TrimEnd('/'), Liveness, StringComparison.OrdinalIgnoreCase);

        var unexpected = exempt.Where(e => !IsLiveness(e) && !(mcpOn && McpTestSupport.IsMcpRoute(e)))
            .Select(e => e.RoutePattern.RawText ?? e.DisplayName ?? "(unnamed)")
            .Distinct()
            .ToList();
        if (unexpected.Count > 0)
            errors.Add($"Exempt from authorization but should not be: {string.Join(", ", unexpected)}");
        if (!exempt.Any(IsLiveness))
            errors.Add($"{Liveness} is not exempt from authorization");
        if (mcpOn && !exempt.Any(McpTestSupport.IsMcpRoute))
            errors.Add($"{GatewayMcpEndpoint.ApiKeySetting} is set but /mcp is not exempt from authorization");

        sw.Stop();

        if (errors.Count > 0)
        {
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} exempt-route error(s)", sw.Elapsed, string.Join("\n", errors)));
        }

        return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
            mcpOn
                ? $"Only {Liveness} and /mcp are exempt from authorization on this host"
                : $"Only {Liveness} is exempt from authorization on this host ({GatewayMcpEndpoint.ApiKeySetting} is not set, so /mcp is not mapped)",
            sw.Elapsed, null));
    }
}
