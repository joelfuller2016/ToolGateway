using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging.Abstractions;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// Drives <see cref="ApiKeyAuthenticationHandler"/> through the real ASP.NET Core authentication
/// pipeline entry points (InitializeAsync/AuthenticateAsync/ChallengeAsync) with in-memory requests.
/// </summary>
public sealed class ApiKeyAuthenticationTest : IPluginTest<ProxyGatewayMarker>
{
    public string TestName => "auth-api-key-handler";
    public string Description => "Authenticates valid, invalid, disabled, expired, and absent API keys and checks claims and challenge responses";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "gateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        void Check(bool condition, string failure)
        {
            if (!condition) errors.Add(failure);
        }

        var validKey = ApiKeyHasher.GenerateKey();
        var disabledKey = ApiKeyHasher.GenerateKey();
        var expiredKey = ApiKeyHasher.GenerateKey();

        var options = new GatewayAuthOptions
        {
            ApiKeys =
            [
                new ApiKeyEntry { Name = "client-a", KeyHash = ApiKeyHasher.Hash(validKey), Scopes = ["chat", "tools.invoke", "chat"] },
                new ApiKeyEntry { Name = "client-disabled", KeyHash = ApiKeyHasher.Hash(disabledKey), Scopes = ["chat"], Enabled = false },
                new ApiKeyEntry { Name = "client-expired", KeyHash = ApiKeyHasher.Hash(expiredKey), Scopes = ["chat"], ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) }
            ]
        };

        // 1. Valid key via X-API-Key
        var (result, _) = await AuthenticateAsync(options, r => r.Headers[ApiKeyAuthenticationHandler.HeaderName] = validKey);
        Check(result.Succeeded, $"Valid X-API-Key did not authenticate: {result.Failure?.Message}");
        if (result.Succeeded)
        {
            var principal = result.Principal!;
            Check(principal.Identity?.Name == "client-a", $"Principal name was '{principal.Identity?.Name}'");
            var scopes = principal.FindAll(GatewayScopes.ScopeClaimType).Select(c => c.Value).ToList();
            Check(scopes.Count == 2, $"Expected 2 de-duplicated scope claims, got {scopes.Count}");
            Check(ScopeEvaluator.HasScope(principal, GatewayScopes.Chat), "Authenticated principal lacks 'chat'");
            Check(!ScopeEvaluator.HasScope(principal, GatewayScopes.Admin), "Authenticated principal unexpectedly has admin");
        }

        // 2. Valid key via Authorization: Bearer
        (result, _) = await AuthenticateAsync(options, r => r.Headers.Authorization = $"Bearer {validKey}");
        Check(result.Succeeded, "Valid key in Authorization: Bearer did not authenticate");

        // 3. Wrong key
        (result, _) = await AuthenticateAsync(options, r => r.Headers[ApiKeyAuthenticationHandler.HeaderName] = ApiKeyHasher.GenerateKey());
        Check(!result.Succeeded && result.Failure is not null, "Unknown key was not rejected with a failure");

        // 4. Disabled key
        (result, _) = await AuthenticateAsync(options, r => r.Headers[ApiKeyAuthenticationHandler.HeaderName] = disabledKey);
        Check(!result.Succeeded && result.Failure?.Message.Contains("disabled", StringComparison.OrdinalIgnoreCase) == true,
            "Disabled key was not rejected as disabled");

        // 5. Expired key
        (result, _) = await AuthenticateAsync(options, r => r.Headers[ApiKeyAuthenticationHandler.HeaderName] = expiredKey);
        Check(!result.Succeeded && result.Failure?.Message.Contains("expired", StringComparison.OrdinalIgnoreCase) == true,
            "Expired key was not rejected as expired");

        // 6. No credentials -> NoResult (lets other schemes / loopback policy decide)
        (result, _) = await AuthenticateAsync(options, _ => { });
        Check(result.None, "Request without credentials did not produce NoResult");

        // 7. Non-gateway bearer (JWT) is ignored by this handler
        (result, _) = await AuthenticateAsync(options, r => r.Headers.Authorization = "Bearer eyJhbGciOiJSUzI1NiJ9.e30.sig");
        Check(result.None, "JWT-shaped bearer token was not ignored by the API key handler");

        // 8. Empty X-API-Key header -> NoResult
        (result, _) = await AuthenticateAsync(options, r => r.Headers[ApiKeyAuthenticationHandler.HeaderName] = "   ");
        Check(result.None, "Blank X-API-Key header did not produce NoResult");

        // 9. Challenge writes 401 + WWW-Authenticate
        var (_, context) = await AuthenticateAsync(options, _ => { }, challenge: true);
        Check(context.Response.StatusCode == StatusCodes.Status401Unauthorized,
            $"Challenge status was {context.Response.StatusCode}, expected 401");
        Check(context.Response.Headers.WWWAuthenticate.ToString().StartsWith("Bearer", StringComparison.Ordinal),
            "Challenge did not set a Bearer WWW-Authenticate header");

        // 10. Scheme selection
        var jwtRequest = new DefaultHttpContext().Request;
        jwtRequest.Headers.Authorization = "Bearer eyJhbGciOiJSUzI1NiJ9.e30.sig";
        Check(GatewayAuthExtensions.SelectScheme(jwtRequest, jwtEnabled: true) == "Bearer",
            "JWT bearer token was not routed to the JWT scheme when enabled");
        Check(GatewayAuthExtensions.SelectScheme(jwtRequest, jwtEnabled: false) == ApiKeyAuthenticationHandler.SchemeName,
            "JWT bearer token was routed to JWT although JWT is disabled");
        var keyRequest = new DefaultHttpContext().Request;
        keyRequest.Headers.Authorization = $"Bearer {validKey}";
        Check(GatewayAuthExtensions.SelectScheme(keyRequest, jwtEnabled: true) == ApiKeyAuthenticationHandler.SchemeName,
            "Gateway key in Authorization header was not routed to the API key scheme");

        // 11. Invalid (rejected) reloaded configuration: authentication fails cleanly instead of throwing
        var failingHandler = new ApiKeyAuthenticationHandler(
            new StaticOptionsMonitor<ApiKeyAuthenticationSchemeOptions>(new ApiKeyAuthenticationSchemeOptions()),
            NullLoggerFactory.Instance,
            UrlEncoder.Default,
            new ThrowingOptionsMonitor<GatewayAuthOptions>(),
            new GatewayInternalCredential());
        var failingContext = new DefaultHttpContext();
        failingContext.Request.Headers[ApiKeyAuthenticationHandler.HeaderName] = validKey;
        await failingHandler.InitializeAsync(
            new AuthenticationScheme(ApiKeyAuthenticationHandler.SchemeName, null, typeof(ApiKeyAuthenticationHandler)),
            failingContext);
        var failing = await failingHandler.AuthenticateAsync();
        Check(!failing.Succeeded && failing.Failure?.Message.Contains("configuration is invalid", StringComparison.Ordinal) == true,
            $"Invalid Auth configuration did not fail API key authentication cleanly: {failing.Failure?.Message}");

        // 12. A reloaded configuration the binder cannot convert fails the same way instead of throwing
        var unbindableHandler = new ApiKeyAuthenticationHandler(
            new StaticOptionsMonitor<ApiKeyAuthenticationSchemeOptions>(new ApiKeyAuthenticationSchemeOptions()),
            NullLoggerFactory.Instance,
            UrlEncoder.Default,
            new ThrowingOptionsMonitor<GatewayAuthOptions>(() =>
                new InvalidOperationException("Failed to convert configuration value at 'Auth:Enabled' to type 'System.Boolean'.")),
            new GatewayInternalCredential());
        var unbindableContext = new DefaultHttpContext();
        unbindableContext.Request.Headers[ApiKeyAuthenticationHandler.HeaderName] = validKey;
        await unbindableHandler.InitializeAsync(
            new AuthenticationScheme(ApiKeyAuthenticationHandler.SchemeName, null, typeof(ApiKeyAuthenticationHandler)),
            unbindableContext);
        var unbindable = await unbindableHandler.AuthenticateAsync();
        Check(!unbindable.Succeeded && unbindable.Failure?.Message.Contains("configuration is invalid", StringComparison.Ordinal) == true,
            $"An Auth configuration that cannot be bound did not fail API key authentication cleanly: {unbindable.Failure?.Message}");

        // 13. The gateway's internal credential: an internal admin principal, for direct loopback callers only
        var internalCredential = new GatewayInternalCredential();
        void FromLoopback(HttpRequest r)
        {
            r.HttpContext.Connection.RemoteIpAddress = IPAddress.Loopback;
            r.Host = new HostString("127.0.0.1:5234");
        }

        (result, _) = await AuthenticateAsync(options, r =>
        {
            FromLoopback(r);
            r.Headers.Authorization = $"Bearer {internalCredential.Key}";
        }, internalCredential: internalCredential);
        Check(result.Succeeded, $"Internal credential from a direct loopback caller did not authenticate: {result.Failure?.Message}");
        if (result.Succeeded)
        {
            Check(result.Principal!.Identity?.Name == GatewayInternalCredential.PrincipalName,
                $"Internal principal name was '{result.Principal.Identity?.Name}'");
            Check(ScopeEvaluator.HasScope(result.Principal, GatewayScopes.Admin), "Internal principal lacks the admin scope");
        }

        (result, _) = await AuthenticateAsync(options, r =>
        {
            r.HttpContext.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
            r.Host = new HostString("gateway.example.com");
            r.Headers.Authorization = $"Bearer {internalCredential.Key}";
        }, internalCredential: internalCredential);
        Check(!result.Succeeded, "Internal credential was accepted from a remote caller");

        (result, _) = await AuthenticateAsync(options, r =>
        {
            FromLoopback(r);
            r.Headers["X-Forwarded-For"] = "203.0.113.7";
            r.Headers.Authorization = $"Bearer {internalCredential.Key}";
        }, internalCredential: internalCredential);
        Check(!result.Succeeded, "Internal credential was accepted through a forwarding proxy on loopback");

        (result, _) = await AuthenticateAsync(options, r =>
        {
            FromLoopback(r);
            r.Headers.Authorization = $"Bearer {new GatewayInternalCredential().Key}";
        }, internalCredential: internalCredential);
        Check(!result.Succeeded, "Another process's internal credential was accepted");

        Check(!internalCredential.ToString().Contains(internalCredential.Key, StringComparison.Ordinal),
            "The internal credential's ToString reveals the credential");

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "API key handler authenticates and rejects credentials correctly" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    private static async Task<(AuthenticateResult Result, HttpContext Context)> AuthenticateAsync(
        GatewayAuthOptions options, Action<HttpRequest> configure, bool challenge = false,
        GatewayInternalCredential? internalCredential = null)
    {
        var handler = new ApiKeyAuthenticationHandler(
            new StaticOptionsMonitor<ApiKeyAuthenticationSchemeOptions>(new ApiKeyAuthenticationSchemeOptions()),
            NullLoggerFactory.Instance,
            UrlEncoder.Default,
            new StaticOptionsMonitor<GatewayAuthOptions>(options),
            internalCredential ?? new GatewayInternalCredential());

        var context = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        configure(context.Request);

        await handler.InitializeAsync(
            new AuthenticationScheme(ApiKeyAuthenticationHandler.SchemeName, null, typeof(ApiKeyAuthenticationHandler)),
            context);

        if (challenge)
        {
            await handler.ChallengeAsync(new AuthenticationProperties());
            return (AuthenticateResult.NoResult(), context);
        }

        return (await handler.AuthenticateAsync(), context);
    }
}
