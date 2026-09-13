using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

public sealed class GatewayMcpAuthHttpTest : IPluginTest<ProxyGatewayMarker>
{
    public string TestName => "mcp-auth-integration";
    public string Description => "MCP retains its deployed credential without bypassing gateway fallback authorization";
    public string PluginName => "gateway";
    public TestCategory Category => TestCategory.Integration;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var mcpKey = Guid.NewGuid().ToString("N");
        var chatKey = ApiKeyHasher.GenerateKey();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Enabled"] = "true",
            ["Auth:ApiKeys:0:Name"] = "chat",
            ["Auth:ApiKeys:0:KeyHash"] = ApiKeyHasher.Hash(chatKey),
            ["Auth:ApiKeys:0:Scopes:0"] = GatewayScopes.Chat
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddGatewayAuth(builder.Configuration);
        builder.Services.AddGatewayMcpAuthentication(mcpKey);
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/mcp", () => "mcp").RequireAuthorization(GatewayMcpAuthentication.PolicyName);
        app.MapGet("/internal", () => "internal");
        app.MapGet("/chat", () => "chat").RequireAuthorization(GatewayScopes.ChatPolicy);
        await app.StartAsync(ct);
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            using var client = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(10) };
            foreach (var (path, token, expected) in new (string, string?, HttpStatusCode)[]
            {
                ("/mcp", null, HttpStatusCode.Unauthorized),
                ("/mcp", "incorrect", HttpStatusCode.Unauthorized),
                ("/mcp", mcpKey, HttpStatusCode.OK),
                ("/mcp", chatKey, HttpStatusCode.Unauthorized),
                ("/internal", mcpKey, HttpStatusCode.Unauthorized),
                ("/chat", mcpKey, HttpStatusCode.Unauthorized),
                ("/chat", chatKey, HttpStatusCode.OK)
            })
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, path);
                request.Headers.Add("X-Forwarded-For", "203.0.113.7");
                if (token is not null) request.Headers.Authorization = new("Bearer", token);
                using var response = await client.SendAsync(request, ct);
                if (response.StatusCode != expected) errors.Add($"{path}: expected {(int)expected}, got {(int)response.StatusCode}");
            }

            // The MCP policy must observe the same fail-closed reload guard as the gateway policies.
            try
            {
                ((IConfigurationBuilder)app.Configuration).AddInMemoryCollection(
                    new Dictionary<string, string?> { ["Auth:Enabled"] = "false" });
            }
            catch (Exception ex) when (ex is Microsoft.Extensions.Options.OptionsValidationException ||
                                       ex is AggregateException aggregate && aggregate.Flatten().InnerExceptions
                                           .Any(e => e is Microsoft.Extensions.Options.OptionsValidationException))
            {
                // Startup-only authentication settings cannot change through a configuration reload.
            }
            using var afterReload = new HttpRequestMessage(HttpMethod.Get, "/mcp");
            afterReload.Headers.Authorization = new("Bearer", mcpKey);
            using var rejected = await client.SendAsync(afterReload, ct);
            if (rejected.StatusCode != HttpStatusCode.Forbidden)
                errors.Add($"MCP after invalid auth reload: expected 403, got {(int)rejected.StatusCode}");
        }
        finally { await app.StopAsync(CancellationToken.None); }
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "MCP and gateway credentials remain isolated" : string.Join("; ", errors), sw.Elapsed, null);
    }
}
