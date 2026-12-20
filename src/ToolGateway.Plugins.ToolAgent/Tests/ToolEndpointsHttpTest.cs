using System.Diagnostics;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Agent;
using ToolGateway.Plugins.ToolAgent.HealthChecks;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.Tests;

/// <summary>
/// Maps the plugin's real routes on an isolated Kestrel app with ASP.NET authentication and the
/// <see cref="GatewayPolicyNames.Tools"/> policy, then verifies 401/403/200, invoke 404/400, not-ready
/// behavior (no MCP contact), and health-check status mapping.
/// </summary>
public sealed class ToolEndpointsHttpTest : IPluginTest<ToolAgentPlugin>
{
    public string TestName => "tool-endpoints-http";
    public string Description => "Runs /v1/tools through routing and authorization: 401/403/200, invoke 404/400, not-ready 503, and health mapping";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => ToolAgentPlugin.PluginName;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        void Check(bool condition, string failure)
        {
            if (!condition) errors.Add(failure);
        }

        var source = new FakeToolSource("weather",
            [
                new SourceTool("get_weather", "Current weather for a city",
                    FakeToolSource.Schema("""{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}"""))
            ],
            call: (_, args, _) => Task.FromResult(new SourceToolResult(false, $"Sunny in {args["city"].GetString()}")));
        var config = new ToolAgentConfig();
        await using var registry = new ToolRegistry([source], config, NullLogger<ToolRegistry>.Instance, TimeProvider.System);

        var plugin = new ToolAgentPlugin(NullLogger<ToolAgentPlugin>.Instance);
        await plugin.InitializeAsync(config, ct);

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "ToolEndpointsTest" });
        builder.Logging.ClearProviders();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>());
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton(registry);
        builder.Services
            .AddAuthentication(HeaderScopeAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, HeaderScopeAuthenticationHandler>(HeaderScopeAuthenticationHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization(o => o.AddPolicy(GatewayPolicyNames.Tools,
            p => p.RequireAuthenticatedUser().RequireClaim("scope", "tools.invoke")));

        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        plugin.RegisterRoutes(app);

        await app.StartAsync(ct);
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            using var client = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(15) };

            async Task<(int Status, string Body)> SendAsync(HttpMethod method, string path, string? scopes, string? body = null)
            {
                using var request = new HttpRequestMessage(method, path);
                if (scopes is not null)
                    request.Headers.TryAddWithoutValidation(HeaderScopeAuthenticationHandler.HeaderName, scopes);
                if (body is not null)
                    request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using var response = await client.SendAsync(request, ct);
                return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
            }

            // Authorization through the real route group policy
            Check((await SendAsync(HttpMethod.Get, "/v1/tools", null)).Status == 401, "Anonymous GET /v1/tools was not 401");
            Check((await SendAsync(HttpMethod.Get, "/v1/tools", "chat")).Status == 403, "Chat-only GET /v1/tools was not 403");

            var (listStatus, listBody) = await SendAsync(HttpMethod.Get, "/v1/tools", "tools.invoke");
            Check(listStatus == 200, $"tools.invoke GET /v1/tools returned {listStatus}");
            if (listStatus == 200)
            {
                using var doc = JsonDocument.Parse(listBody);
                var first = doc.RootElement.GetProperty("data")[0];
                Check(first.GetProperty("type").GetString() == "function" &&
                      first.GetProperty("function").GetProperty("name").GetString() == "weather__get_weather",
                    $"Tool list body unexpected: {listBody}");
            }

            // Invocation
            Check((await SendAsync(HttpMethod.Post, "/v1/tools/weather__get_weather/invoke", null, """{"arguments":{"city":"Oslo"}}""")).Status == 401,
                "Anonymous invoke was not 401");
            var (okStatus, okBody) = await SendAsync(HttpMethod.Post, "/v1/tools/weather__get_weather/invoke", "tools.invoke", """{"arguments":{"city":"Oslo"}}""");
            Check(okStatus == 200 && okBody.Contains("\"content\":\"Sunny in Oslo\"", StringComparison.Ordinal) &&
                  okBody.Contains("\"is_error\":false", StringComparison.Ordinal), $"Invoke returned {okStatus}: {okBody}");

            var (unknownStatus, unknownBody) = await SendAsync(HttpMethod.Post, "/v1/tools/weather__nope/invoke", "tools.invoke", """{"arguments":{}}""");
            Check(unknownStatus == 404 && ErrorType(unknownBody) == "not_found_error", $"Unknown tool returned {unknownStatus}: {unknownBody}");

            var (blankStatus, blankBody) = await SendAsync(HttpMethod.Post, "/v1/tools/%20/invoke", "tools.invoke", """{"arguments":{}}""");
            Check(blankStatus == 404 && ErrorType(blankBody) == "not_found_error", $"Whitespace-only tool name returned {blankStatus}: {blankBody}");

            var (missingStatus, missingBody) = await SendAsync(HttpMethod.Post, "/v1/tools/weather__get_weather/invoke", "tools.invoke", """{"arguments":{}}""");
            Check(missingStatus == 400 && ErrorType(missingBody) == "invalid_request_error", $"Missing argument returned {missingStatus}: {missingBody}");

            var (arrayStatus, _) = await SendAsync(HttpMethod.Post, "/v1/tools/weather__get_weather/invoke", "tools.invoke", """{"arguments":[1]}""");
            Check(arrayStatus == 400, $"Array arguments returned {arrayStatus}");

            // A disabled agent whose settings would not validate leaves the plugin ready and the tools API available
            await plugin.InitializeAsync(new ToolAgentConfig
            {
                Agent = new AgentOptions { Enabled = false, InferenceBaseUrl = "", DefaultModelId = "retired-model" }
            }, ct);
            var (agentOffStatus, agentOffBody) = await SendAsync(HttpMethod.Get, "/v1/tools", "tools.invoke");
            Check(plugin.Status == PluginStatus.Ready && agentOffStatus == 200,
                $"A disabled agent with invalid settings left the plugin {plugin.Status} and GET /v1/tools at {agentOffStatus}: {agentOffBody}");

            // Not ready: endpoints return 503 and nothing contacts the tool source
            await plugin.ShutdownAsync(ct);
            var listsBefore = source.ListCount;
            var (disabledStatus, disabledBody) = await SendAsync(HttpMethod.Get, "/v1/tools", "tools.invoke");
            Check(disabledStatus == 503 && ErrorType(disabledBody) == "service_unavailable", $"Disabled plugin GET /v1/tools returned {disabledStatus}: {disabledBody}");
            var (statusCode, statusBody) = await SendAsync(HttpMethod.Get, "/api/tool-agent/status", null);
            Check(statusCode == 200 && statusBody.Contains("\"toolCount\":0", StringComparison.OrdinalIgnoreCase), $"Status endpoint returned {statusCode}: {statusBody}");

            var health = await new McpServersHealthCheck(registry, plugin, Options.Create(config)).CheckHealthAsync(new HealthCheckContext(), ct);
            Check(health.Status == HealthStatus.Healthy && health.Description?.Contains("not contacted", StringComparison.Ordinal) == true,
                $"Health check for a disabled plugin returned {health.Status}: {health.Description}");
            Check(source.ListCount == listsBefore, "A disabled plugin still listed tools from its MCP source");

            var failedPlugin = new ToolAgentPlugin(NullLogger<ToolAgentPlugin>.Instance);
            await failedPlugin.InitializeAsync(new ToolAgentConfig { ToolCallTimeoutSeconds = 0 }, ct);
            var failedHealth = await new McpServersHealthCheck(registry, failedPlugin, Options.Create(config)).CheckHealthAsync(new HealthCheckContext(), ct);
            Check(failedPlugin.Status == PluginStatus.Error && failedHealth.Status == HealthStatus.Unhealthy,
                $"Misconfigured plugin health was {failedHealth.Status} (status {failedPlugin.Status})");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            errors.Add($"Tool endpoint test failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            await app.StopAsync(CancellationToken.None);
        }

        // Health status mapping
        static ToolCatalog Catalog(params ToolSourceStatus[] sources) => new([], sources, DateTimeOffset.UtcNow);
        Check(McpServersHealthCheck.Evaluate(Catalog()).Status == HealthStatus.Healthy, "No servers was not Healthy");
        Check(McpServersHealthCheck.Evaluate(Catalog(new("a", true, 1, null), new("b", true, 2, null))).Status == HealthStatus.Healthy,
            "All servers healthy was not Healthy");
        Check(McpServersHealthCheck.Evaluate(Catalog(new("a", true, 1, null), new("b", false, 0, "x"))).Status == HealthStatus.Degraded,
            "Partial availability was not Degraded");
        Check(McpServersHealthCheck.Evaluate(Catalog(new("a", false, 0, "x"), new("b", false, 0, "y"))).Status == HealthStatus.Unhealthy,
            "All servers failing was not Unhealthy");

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Tool endpoints enforce the tools policy, map errors, respect plugin state, and report health correctly" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    private static string? ErrorType(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.GetProperty("error").GetProperty("type").GetString();
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>Test-only scheme: authenticates when <c>X-Test-Scopes</c> is present and emits one <c>scope</c> claim per value.</summary>
internal sealed class HeaderScopeAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "TestScopes";
    public const string HeaderName = "X-Test-Scopes";

    public HeaderScopeAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : base(options, logger, encoder)
    {
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(HeaderName, out var value))
            return Task.FromResult(AuthenticateResult.NoResult());

        var claims = value.ToString()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(scope => new Claim("scope", scope))
            .Append(new Claim(ClaimTypes.Name, "test-client"));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }
}
