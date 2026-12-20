using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// Boots isolated Kestrel apps on random loopback ports with <see cref="GatewayAuthExtensions.AddGatewayAuth"/>
/// and ephemeral, randomly generated keys, then exercises the complete authentication and authorization
/// pipeline over real HTTP — including the successful admin-key path through a forwarded request and
/// fail-closed behavior after rejected configuration reloads — without touching the running gateway.
/// </summary>
public sealed class AuthPipelineHttpTest : IPluginTest<ProxyGatewayMarker>
{
    public string TestName => "auth-pipeline-http";
    public string Description => "Runs the auth pipeline over HTTP: keys, scopes, loopback rules, and fail-closed rejected reloads (enabled and disabled hosts)";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    private static readonly (string Name, string Value) Forwarded = ("X-Forwarded-For", "203.0.113.7");

    // A credential a client sends for a proxied backend (user "upstream"), never read by the gateway.
    private const string BackendBasic = "Basic dXBzdHJlYW06c2VjcmV0";
    private const string JwtIssuer = "https://idp.pipeline.test/";
    private const string JwtAudience = "toolgateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        var adminKey = ApiKeyHasher.GenerateKey();
        var chatKey = ApiKeyHasher.GenerateKey();

        try
        {
            // --- Auth enabled -------------------------------------------------------------
            await using (var gateway = await IsolatedGateway.StartAsync(new Dictionary<string, string?>
            {
                ["Auth:Enabled"] = "true",
                ["Auth:TrustLoopbackForInternal"] = "true",
                ["Auth:ApiKeys:0:Name"] = "pipeline-admin",
                ["Auth:ApiKeys:0:KeyHash"] = ApiKeyHasher.Hash(adminKey),
                ["Auth:ApiKeys:0:Scopes:0"] = GatewayScopes.Admin,
                ["Auth:ApiKeys:1:Name"] = "pipeline-chat",
                ["Auth:ApiKeys:1:KeyHash"] = ApiKeyHasher.Hash(chatKey),
                ["Auth:ApiKeys:1:Scopes:0"] = GatewayScopes.Chat
            }, ct))
            {
                // Internal surface
                await gateway.ExpectAsync("/internal", HttpStatusCode.OK, "internal, direct, anonymous", errors, ct);
                await gateway.ExpectAsync("/internal", HttpStatusCode.Unauthorized, "internal, forwarded, anonymous", errors, ct, Forwarded);
                await gateway.ExpectAsync("/internal", HttpStatusCode.OK, "internal, forwarded, admin X-API-Key", errors, ct, Forwarded, ("X-API-Key", adminKey));
                await gateway.ExpectAsync("/internal", HttpStatusCode.OK, "internal, forwarded, admin bearer", errors, ct, Forwarded, ("Authorization", $"Bearer {adminKey}"));
                await gateway.ExpectAsync("/internal", HttpStatusCode.Forbidden, "internal, forwarded, chat-only key", errors, ct, Forwarded, ("X-API-Key", chatKey));
                await gateway.ExpectAsync("/internal", HttpStatusCode.Forbidden, "internal, direct, chat-only key (credentials judged alone)", errors, ct, ("X-API-Key", chatKey));
                await gateway.ExpectAsync("/internal", HttpStatusCode.Unauthorized, "internal, direct, unknown key", errors, ct, ("X-API-Key", ApiKeyHasher.GenerateKey()));

                // Authorization meant for a proxied backend is not a gateway credential: a direct local caller keeps
                // loopback trust, a forwarded one is still refused, and a gateway key in Authorization is judged alone.
                await gateway.ExpectAsync("/internal", HttpStatusCode.OK, "internal, direct, backend Basic credential", errors, ct, ("Authorization", BackendBasic));
                await gateway.ExpectAsync("/internal", HttpStatusCode.OK, "internal, direct, backend bearer token (JWT off)", errors, ct, ("Authorization", "Bearer upstream-token"));
                await gateway.ExpectAsync("/internal", HttpStatusCode.Unauthorized, "internal, forwarded, backend Basic credential", errors, ct, Forwarded, ("Authorization", BackendBasic));
                await gateway.ExpectAsync("/internal", HttpStatusCode.Unauthorized, "internal, direct, unknown bearer gateway key", errors, ct, ("Authorization", $"Bearer {ApiKeyHasher.GenerateKey()}"));

                // Scoped surface never trusts loopback
                await gateway.ExpectAsync("/chat", HttpStatusCode.Unauthorized, "chat, direct, anonymous", errors, ct);
                await gateway.ExpectAsync("/chat", HttpStatusCode.OK, "chat, forwarded, chat key", errors, ct, Forwarded, ("X-API-Key", chatKey));
                await gateway.ExpectAsync("/chat", HttpStatusCode.OK, "chat, forwarded, admin key", errors, ct, Forwarded, ("X-API-Key", adminKey));

                // Anonymous endpoint
                await gateway.ExpectAsync("/live", HttpStatusCode.OK, "live, forwarded, anonymous", errors, ct, Forwarded);

                // Challenge format
                using (var challenge = await gateway.Client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/chat"), ct))
                {
                    var type = TryGetErrorType(await challenge.Content.ReadAsStringAsync(ct));
                    if (type != "authentication_error")
                        errors.Add($"401 body error.type was '{type}', expected 'authentication_error'");
                    if (!challenge.Headers.WwwAuthenticate.Any(h => h.Scheme == "Bearer"))
                        errors.Add("401 response lacks a Bearer WWW-Authenticate header");
                }

                // A key entry the configuration binder cannot read rejects the whole reload instead of silently
                // dropping that key: the admin key, still readable, is denied too until the entry is fixed.
                gateway.Reload(new Dictionary<string, string?> { ["Auth:ApiKeys:1:ExpiresAt"] = "not-a-date" });
                await gateway.ExpectDeniedAsync("/internal", "internal, forwarded, admin key after a reload with an unreadable key entry", errors, ct, Forwarded, ("X-API-Key", adminKey));
                await gateway.ExpectDeniedAsync("/chat", "chat, forwarded, chat key after a reload with an unreadable key entry", errors, ct, Forwarded, ("X-API-Key", chatKey));
                gateway.Reload(new Dictionary<string, string?> { ["Auth:ApiKeys:1:ExpiresAt"] = "2999-01-01T00:00:00Z" });
                await gateway.ExpectAsync("/internal", HttpStatusCode.OK, "internal, forwarded, admin key after the key entry is fixed", errors, ct, Forwarded, ("X-API-Key", adminKey));
                await gateway.ExpectAsync("/chat", HttpStatusCode.OK, "chat, forwarded, chat key after the key entry is fixed", errors, ct, Forwarded, ("X-API-Key", chatKey));

                // A reload the binder cannot convert at all (a non-boolean Auth:Enabled) fails closed with 401, not a
                // 500, and the host recovers once the value is valid again.
                gateway.Reload(new Dictionary<string, string?> { ["Auth:Enabled"] = "not-a-boolean" });
                await gateway.ExpectAsync("/internal", HttpStatusCode.Unauthorized, "internal, direct, anonymous after an unconvertible reload", errors, ct);
                await gateway.ExpectAsync("/internal", HttpStatusCode.Unauthorized, "internal, forwarded, admin key after an unconvertible reload", errors, ct, Forwarded, ("X-API-Key", adminKey));
                await gateway.ExpectAsync("/chat", HttpStatusCode.Unauthorized, "chat, forwarded, chat key after an unconvertible reload", errors, ct, Forwarded, ("X-API-Key", chatKey));
                await gateway.ExpectAsync("/live", HttpStatusCode.OK, "live with a key after an unconvertible reload", errors, ct, Forwarded, ("X-API-Key", chatKey));
                gateway.Reload(new Dictionary<string, string?> { ["Auth:Enabled"] = "true" });
                await gateway.ExpectAsync("/internal", HttpStatusCode.OK, "internal, direct, anonymous after Auth:Enabled is valid again", errors, ct);
                await gateway.ExpectAsync("/internal", HttpStatusCode.OK, "internal, forwarded, admin key after Auth:Enabled is valid again", errors, ct, Forwarded, ("X-API-Key", adminKey));
                await gateway.ExpectAsync("/chat", HttpStatusCode.OK, "chat, forwarded, chat key after Auth:Enabled is valid again", errors, ct, Forwarded, ("X-API-Key", chatKey));

                // A rejected reload fails closed: nothing that was allowed stays allowed, and nothing becomes a 500.
                gateway.Reload(new Dictionary<string, string?> { ["Auth:ApiKeys:0:KeyHash"] = "not-a-valid-hash" });
                await gateway.ExpectDeniedAsync("/internal", "internal, forwarded, admin key after invalid reload", errors, ct, Forwarded, ("X-API-Key", adminKey));
                await gateway.ExpectDeniedAsync("/internal", "internal, direct, anonymous after invalid reload", errors, ct);
                await gateway.ExpectDeniedAsync("/chat", "chat, forwarded, chat key after invalid reload", errors, ct, Forwarded, ("X-API-Key", chatKey));
                await gateway.ExpectAsync("/live", HttpStatusCode.OK, "live after invalid reload (anonymous liveness unaffected)", errors, ct, Forwarded);
            }

            // --- Auth enabled with OAuth JWT (static signing key, no network) ---------------
            using (var rsa = RSA.Create(2048))
            {
                var signingKey = new RsaSecurityKey(rsa) { KeyId = "pipeline-jwt" };
                await using var jwtGateway = await IsolatedGateway.StartAsync(new Dictionary<string, string?>
                {
                    ["Auth:Enabled"] = "true",
                    ["Auth:TrustLoopbackForInternal"] = "true",
                    ["Auth:Jwt:Authority"] = JwtIssuer,
                    ["Auth:Jwt:Audience"] = JwtAudience
                }, ct, services => services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
                {
                    // Configure runs before the framework's post-configure step, which then uses this static
                    // configuration instead of OIDC discovery.
                    var configuration = new OpenIdConnectConfiguration { Issuer = JwtIssuer };
                    configuration.SigningKeys.Add(signingKey);
                    options.Configuration = configuration;
                }));

                // With JWT enabled every bearer token is a gateway credential attempt and is judged on its own, even
                // from loopback; a backend's Basic credential still is not one.
                await jwtGateway.ExpectAsync("/internal", HttpStatusCode.OK, "JWT host, internal, direct, backend Basic credential", errors, ct, ("Authorization", BackendBasic));
                await jwtGateway.ExpectAsync("/internal", HttpStatusCode.Unauthorized, "JWT host, internal, direct, invalid bearer token", errors, ct, ("Authorization", "Bearer eyJhbGciOiJSUzI1NiJ9.e30.sig"));
                await jwtGateway.ExpectAsync("/internal", HttpStatusCode.Forbidden, "JWT host, internal, direct, chat-scoped token (judged alone)", errors, ct,
                    ("Authorization", $"Bearer {Jwt(signingKey, GatewayScopes.Chat)}"));
                await jwtGateway.ExpectAsync("/internal", HttpStatusCode.OK, "JWT host, internal, forwarded, admin token", errors, ct, Forwarded,
                    ("Authorization", $"Bearer {Jwt(signingKey, GatewayScopes.Admin)}"));
                await jwtGateway.ExpectAsync("/chat", HttpStatusCode.OK, "JWT host, chat, forwarded, chat-scoped token", errors, ct, Forwarded,
                    ("Authorization", $"Bearer {Jwt(signingKey, GatewayScopes.Chat)}"));
            }

            // --- Auth disabled at startup --------------------------------------------------
            await using (var open = await IsolatedGateway.StartAsync(new Dictionary<string, string?> { ["Auth:Enabled"] = "false" }, ct))
            {
                await open.ExpectAsync("/internal", HttpStatusCode.OK, "disabled host, internal, forwarded, anonymous", errors, ct, Forwarded);
                await open.ExpectAsync("/chat", HttpStatusCode.OK, "disabled host, chat, anonymous", errors, ct);

                // Enabling auth by reload cannot rebuild the policies; it must deny rather than stay silently open.
                open.Reload(new Dictionary<string, string?> { ["Auth:Enabled"] = "true" });
                await open.ExpectDeniedAsync("/internal", "disabled host after Enabled=true reload, internal", errors, ct, Forwarded);
                await open.ExpectDeniedAsync("/chat", "disabled host after Enabled=true reload, chat", errors, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            errors.Add($"Pipeline test failed: {ex.GetType().Name}: {ex.Message}");
        }

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Auth pipeline enforces keys, scopes, loopback rules, and fails closed on rejected reloads" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    /// <summary>
    /// True when <paramref name="ex"/> is, or wraps, the rejection of reloaded options: a validation failure, or a
    /// value the configuration binder cannot convert.
    /// </summary>
    private static bool IsRejectedReload(Exception ex) => ex switch
    {
        OptionsValidationException => true,
        InvalidOperationException => true,
        AggregateException aggregate => aggregate.Flatten().InnerExceptions.Any(IsRejectedReload),
        { InnerException: { } inner } => IsRejectedReload(inner),
        _ => false
    };

    /// <summary>A valid access token for the JWT host, carrying <paramref name="scope"/>.</summary>
    private static string Jwt(SecurityKey key, string scope)
    {
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = JwtIssuer,
            Audience = JwtAudience,
            IssuedAt = now.AddMinutes(-1),
            NotBefore = now.AddMinutes(-1),
            Expires = now.AddMinutes(10),
            Claims = new Dictionary<string, object> { ["scope"] = scope, ["sub"] = "pipeline-client" },
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256)
        });
    }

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

    /// <summary>An isolated app with only in-memory configuration, gateway auth, and three probe endpoints.</summary>
    private sealed class IsolatedGateway : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private IsolatedGateway(WebApplication app, HttpClient client)
        {
            _app = app;
            Client = client;
        }

        public HttpClient Client { get; }

        public static async Task<IsolatedGateway> StartAsync(Dictionary<string, string?> settings, CancellationToken ct,
            Action<IServiceCollection>? configureServices = null)
        {
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "AuthPipelineTest" });
            builder.Logging.ClearProviders();

            // Isolate from the host machine: drop appsettings.json and environment providers so inherited Auth values
            // cannot change what this test exercises. A provider must exist before UseUrls writes the server URL.
            builder.Configuration.Sources.Clear();
            builder.Configuration.AddInMemoryCollection(settings);
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddGatewayAuth(builder.Configuration);
            configureServices?.Invoke(builder.Services);

            var app = builder.Build();
            try
            {
                app.UseAuthentication();
                app.UseAuthorization();
                app.MapGet("/internal", () => "internal");                                         // fallback policy
                app.MapGet("/chat", () => "chat").RequireAuthorization(GatewayScopes.ChatPolicy); // scoped surface
                app.MapGet("/live", () => "live").AllowAnonymous();

                await app.StartAsync(ct);
                var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
                return new IsolatedGateway(app, new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(10) });
            }
            catch
            {
                await app.DisposeAsync();
                throw;
            }
        }

        /// <summary>Applies configuration overrides; a reload the options reject is an expected outcome.</summary>
        public void Reload(Dictionary<string, string?> overrides)
        {
            try
            {
                ((IConfigurationBuilder)_app.Configuration).AddInMemoryCollection(overrides);
            }
            catch (Exception ex) when (IsRejectedReload(ex))
            {
                // The options monitor rebinds immediately, and the binder or the validator rejects the change — expected.
            }
        }

        public async Task ExpectAsync(string path, HttpStatusCode expected, string label, List<string> errors, CancellationToken ct,
            params (string Name, string Value)[] headers)
        {
            var status = await SendAsync(path, ct, headers);
            if (status != expected)
                errors.Add($"{label}: got {(int)status}, expected {(int)expected}");
        }

        public async Task ExpectDeniedAsync(string path, string label, List<string> errors, CancellationToken ct,
            params (string Name, string Value)[] headers)
        {
            var status = await SendAsync(path, ct, headers);
            if (status is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
                errors.Add($"{label}: got {(int)status}, expected 401 or 403 (fail closed without a server error)");
        }

        private async Task<HttpStatusCode> SendAsync(string path, CancellationToken ct, (string Name, string Value)[] headers)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            foreach (var (name, value) in headers)
                request.Headers.TryAddWithoutValidation(name, value);
            using var response = await Client.SendAsync(request, ct);
            return response.StatusCode;
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.StopAsync(CancellationToken.None);
            await _app.DisposeAsync();
        }
    }
}
