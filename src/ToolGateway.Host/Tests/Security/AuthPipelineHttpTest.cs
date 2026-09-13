using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// Boots an isolated Kestrel app on a random loopback port with <see cref="GatewayAuthExtensions.AddGatewayAuth"/>
/// and ephemeral, randomly generated keys, then exercises the complete authentication and authorization
/// pipeline over real HTTP — including the successful admin-key path through a forwarded request —
/// without touching the running gateway's configuration.
/// </summary>
public sealed class AuthPipelineHttpTest : IPluginTest<ProxyGatewayMarker>
{
    public string TestName => "auth-pipeline-http";
    public string Description => "Runs the auth pipeline over HTTP: admin/chat/invalid keys, forwarded vs direct callers, scoped routes, and invalid config reload";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        var adminKey = ApiKeyHasher.GenerateKey();
        var chatKey = ApiKeyHasher.GenerateKey();

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "AuthPipelineTest" });
        builder.Logging.ClearProviders();

        // Isolate from the host machine: drop appsettings.json and environment providers so inherited
        // Auth:Jwt or Auth:ApiKeys values cannot change what this test exercises. A provider must exist
        // before UseUrls, which writes the server URL through configuration.
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Enabled"] = "true",
            ["Auth:TrustLoopbackForInternal"] = "true",
            ["Auth:ApiKeys:0:Name"] = "pipeline-admin",
            ["Auth:ApiKeys:0:KeyHash"] = ApiKeyHasher.Hash(adminKey),
            ["Auth:ApiKeys:0:Scopes:0"] = GatewayScopes.Admin,
            ["Auth:ApiKeys:1:Name"] = "pipeline-chat",
            ["Auth:ApiKeys:1:KeyHash"] = ApiKeyHasher.Hash(chatKey),
            ["Auth:ApiKeys:1:Scopes:0"] = GatewayScopes.Chat
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddGatewayAuth(builder.Configuration);

        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/internal", () => "internal");                                         // fallback: internal policy
        app.MapGet("/chat", () => "chat").RequireAuthorization(GatewayScopes.ChatPolicy); // scoped public surface
        app.MapGet("/live", () => "live").AllowAnonymous();

        await app.StartAsync(ct);
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            using var client = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(10) };
            (string, string) forwarded = ("X-Forwarded-For", "203.0.113.7");

            async Task Expect(string path, HttpStatusCode expected, string label, params (string Name, string Value)[] headers)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, path);
                foreach (var (name, value) in headers)
                    request.Headers.TryAddWithoutValidation(name, value);
                using var response = await client.SendAsync(request, ct);
                if (response.StatusCode != expected)
                    errors.Add($"{label}: got {(int)response.StatusCode}, expected {(int)expected}");
            }

            // Internal surface
            await Expect("/internal", HttpStatusCode.OK, "internal, direct, anonymous");
            await Expect("/internal", HttpStatusCode.Unauthorized, "internal, forwarded, anonymous", forwarded);
            await Expect("/internal", HttpStatusCode.OK, "internal, forwarded, admin X-API-Key", forwarded, ("X-API-Key", adminKey));
            await Expect("/internal", HttpStatusCode.OK, "internal, forwarded, admin bearer", forwarded, ("Authorization", $"Bearer {adminKey}"));
            await Expect("/internal", HttpStatusCode.Forbidden, "internal, forwarded, chat-only key", forwarded, ("X-API-Key", chatKey));
            await Expect("/internal", HttpStatusCode.Forbidden, "internal, direct, chat-only key (credentials judged alone)", ("X-API-Key", chatKey));
            await Expect("/internal", HttpStatusCode.Unauthorized, "internal, direct, unknown key", ("X-API-Key", ApiKeyHasher.GenerateKey()));

            // Scoped surface never trusts loopback
            await Expect("/chat", HttpStatusCode.Unauthorized, "chat, direct, anonymous");
            await Expect("/chat", HttpStatusCode.OK, "chat, forwarded, chat key", forwarded, ("X-API-Key", chatKey));
            await Expect("/chat", HttpStatusCode.OK, "chat, forwarded, admin key", forwarded, ("X-API-Key", adminKey));

            // Anonymous endpoint
            await Expect("/live", HttpStatusCode.OK, "live, forwarded, anonymous", forwarded);

            // Challenge format
            using (var challenge = await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/chat"), ct))
            {
                var body = await challenge.Content.ReadAsStringAsync(ct);
                var type = TryGetErrorType(body);
                if (type != "authentication_error")
                    errors.Add($"401 body error.type was '{type}', expected 'authentication_error'");
                if (!challenge.Headers.WwwAuthenticate.Any(h => h.Scheme == "Bearer"))
                    errors.Add("401 response lacks a Bearer WWW-Authenticate header");
            }

            // Invalid configuration reload must fail closed rather than being applied. The options
            // monitor re-validates as soon as the reload fires, so the validator may throw from the
            // reload itself; that rejection is the expected outcome, and later requests must still fail.
            if (app.Configuration is IConfigurationBuilder configurationBuilder)
            {
                try
                {
                    configurationBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Auth:ApiKeys:0:KeyHash"] = "not-a-valid-hash"
                    });
                }
                catch (Exception ex) when (ContainsValidationFailure(ex))
                {
                    // Reload rejected by GatewayAuthOptionsValidator — expected.
                }

                using var afterReload = new HttpRequestMessage(HttpMethod.Get, "/internal");
                afterReload.Headers.TryAddWithoutValidation(forwarded.Item1, forwarded.Item2);
                afterReload.Headers.TryAddWithoutValidation("X-API-Key", adminKey);
                using var reloadResponse = await client.SendAsync(afterReload, ct);
                if (reloadResponse.IsSuccessStatusCode)
                    errors.Add($"Request succeeded ({(int)reloadResponse.StatusCode}) after an invalid Auth configuration reload");
            }
            else
            {
                errors.Add("App configuration does not support adding sources; reload validation not exercised");
            }
        }
        catch (Exception ex)
        {
            errors.Add($"Pipeline test failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            await app.StopAsync(CancellationToken.None);
        }

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Auth pipeline enforces keys, scopes, loopback rules, and reload validation over HTTP" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    /// <summary>True when <paramref name="ex"/> is, or wraps, an options validation failure.</summary>
    private static bool ContainsValidationFailure(Exception ex) => ex switch
    {
        Microsoft.Extensions.Options.OptionsValidationException => true,
        AggregateException aggregate => aggregate.Flatten().InnerExceptions.Any(ContainsValidationFailure),
        { InnerException: { } inner } => ContainsValidationFailure(inner),
        _ => false
    };

    private static string? TryGetErrorType(string body)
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
