using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// Verifies loopback trust detection, scope evaluation, and the internal-access authorization handler.
/// </summary>
public sealed class LoopbackAndScopeTest : IPluginTest<ProxyGatewayMarker>
{
    public string TestName => "auth-loopback-and-scopes";
    public string Description => "Checks loopback trust against proxies/tunnels, scope claim parsing, and internal access decisions";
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

        // --- Loopback trust ---------------------------------------------------
        Check(LoopbackTrust.IsTrustedLoopback(Ctx(IPAddress.Loopback, "localhost:5234")), "127.0.0.1 + localhost host not trusted");
        Check(LoopbackTrust.IsTrustedLoopback(Ctx(IPAddress.IPv6Loopback, "[::1]:5234")), "::1 + [::1] host not trusted");
        Check(LoopbackTrust.IsTrustedLoopback(Ctx(IPAddress.Loopback.MapToIPv6(), "127.0.0.1:5234")), "IPv4-mapped loopback not trusted");
        Check(!LoopbackTrust.IsTrustedLoopback(Ctx(IPAddress.Parse("192.168.1.20"), "localhost:5234")), "LAN address trusted");
        Check(!LoopbackTrust.IsTrustedLoopback(Ctx(null, "localhost:5234")), "Missing remote address trusted");
        Check(!LoopbackTrust.IsTrustedLoopback(Ctx(IPAddress.Loopback, "joels-dell7720.tail85d2f2.ts.net")),
            "Tunnel hostname on a loopback socket was trusted (Tailscale Funnel/Serve case)");
        Check(!LoopbackTrust.IsTrustedLoopback(Ctx(IPAddress.Loopback, "localhost:5234", ("X-Forwarded-For", "203.0.113.7"))),
            "Loopback request with X-Forwarded-For was trusted");
        Check(!LoopbackTrust.IsTrustedLoopback(Ctx(IPAddress.Loopback, "localhost:5234", ("Forwarded", "for=203.0.113.7"))),
            "Loopback request with Forwarded header was trusted");
        foreach (var (name, value) in new[]
                 {
                     ("Via", "1.1 proxy"), ("X-Client-IP", "203.0.113.7"), ("X-Forwarded-Port", "443"),
                     ("X-Forwarded-Server", "edge"), ("x-forwarded-anything", "1"), ("tailscale-user-name", "Alice"),
                     ("Tailscale-Headers-Info", "x")
                 })
        {
            Check(!LoopbackTrust.IsTrustedLoopback(Ctx(IPAddress.Loopback, "localhost:5234", (name, value))),
                $"Loopback request with proxy header '{name}' was trusted");
        }
        Check(LoopbackTrust.IsTrustedLoopback(Ctx(IPAddress.Loopback, "localhost:5234", ("X-Trace-Id", "abc"), ("Accept", "*/*"))),
            "Ordinary non-forwarding headers made a direct local request untrusted");
        Check(!LoopbackTrust.IsTrustedLoopback(Ctx(IPAddress.Loopback, "")), "Empty Host header trusted");

        // --- Scope evaluation -------------------------------------------------
        var spaceDelimited = Principal(("scope", "chat tools.invoke"));
        Check(ScopeEvaluator.HasScope(spaceDelimited, GatewayScopes.Chat), "Space-delimited 'scope' claim not parsed (chat)");
        Check(ScopeEvaluator.HasScope(spaceDelimited, GatewayScopes.ToolsInvoke), "Space-delimited 'scope' claim not parsed (tools.invoke)");
        Check(!ScopeEvaluator.HasScope(spaceDelimited, GatewayScopes.Admin), "Non-admin principal reported admin");

        var scpClaims = Principal(("scp", "tools.invoke"), ("scp", "chat"));
        Check(ScopeEvaluator.HasScope(scpClaims, GatewayScopes.Chat), "Repeated 'scp' claims not parsed");

        var admin = Principal(("scope", "gateway.admin"));
        Check(ScopeEvaluator.HasScope(admin, GatewayScopes.ToolsInvoke), "Admin scope did not satisfy tools.invoke");

        Check(!ScopeEvaluator.HasScope(Principal(("scope", "chatty")), GatewayScopes.Chat), "Scope matched by prefix");
        Check(!ScopeEvaluator.HasScope(Principal(("role", "chat")), GatewayScopes.Chat), "Non-scope claim type treated as scope");
        var unauthenticated = new ClaimsPrincipal(new ClaimsIdentity([new Claim("scope", "gateway.admin")]));
        Check(!ScopeEvaluator.HasScope(unauthenticated, GatewayScopes.Chat), "Unauthenticated identity's scopes were honored");

        var mixed = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "client-1")], authenticationType: "test"));
        mixed.AddIdentity(new ClaimsIdentity([new Claim("scope", "gateway.admin")]));
        Check(!ScopeEvaluator.HasScope(mixed, GatewayScopes.Chat),
            "Admin scope on an unauthenticated secondary identity was honored because another identity is authenticated");
        Check(!ScopeEvaluator.HasScope(null, GatewayScopes.Chat), "Null principal reported a scope");

        // --- Internal access handler -----------------------------------------
        var trusting = new GatewayAuthOptions { TrustLoopbackForInternal = true };
        var strict = new GatewayAuthOptions { TrustLoopbackForInternal = false };
        var anonymous = new ClaimsPrincipal(new ClaimsIdentity());

        Check(await InternalAllowed(trusting, anonymous, Ctx(IPAddress.Loopback, "localhost:5234")),
            "Trusted loopback caller denied internal access");
        Check(!await InternalAllowed(strict, anonymous, Ctx(IPAddress.Loopback, "localhost:5234")),
            "Loopback caller allowed although TrustLoopbackForInternal=false");
        Check(!await InternalAllowed(trusting, anonymous, Ctx(IPAddress.Loopback, "localhost:5234", ("X-API-Key", "tgk_bad"))),
            "Loopback caller with an invalid key was rescued by loopback trust");
        Check(!await InternalAllowed(trusting, anonymous, Ctx(IPAddress.Parse("10.0.0.5"), "localhost:5234")),
            "Remote anonymous caller allowed internal access");
        Check(await InternalAllowed(strict, admin, Ctx(IPAddress.Parse("10.0.0.5"), "gateway.example.com")),
            "Remote admin denied internal access");
        Check(!await InternalAllowed(strict, spaceDelimited, Ctx(IPAddress.Parse("10.0.0.5"), "gateway.example.com")),
            "Remote non-admin key allowed internal access");

        // Only gateway credential attempts disqualify loopback trust; an Authorization header meant for a proxied
        // backend does not, unless JWT is enabled and it is a bearer token (which then goes to JWT validation).
        const string basic = "Basic dXBzdHJlYW06c2VjcmV0";
        Check(await InternalAllowed(trusting, anonymous, Ctx(IPAddress.Loopback, "localhost:5234", ("Authorization", basic))),
            "A loopback caller with a backend's Basic credential lost loopback trust");
        Check(await InternalAllowed(trusting, anonymous, Ctx(IPAddress.Loopback, "localhost:5234", ("Authorization", "Bearer upstream-token"))),
            "A loopback caller with a backend's bearer token lost loopback trust although JWT is disabled");
        Check(!await InternalAllowed(trusting, anonymous, Ctx(IPAddress.Loopback, "localhost:5234", ("Authorization", "Bearer upstream-token")), jwtEnabled: true),
            "A loopback caller with a bearer token kept loopback trust although JWT is enabled (the token goes to JWT validation)");
        Check(await InternalAllowed(trusting, anonymous, Ctx(IPAddress.Loopback, "localhost:5234", ("Authorization", basic)), jwtEnabled: true),
            "A loopback caller with a backend's Basic credential lost loopback trust with JWT enabled");
        Check(!await InternalAllowed(trusting, anonymous, Ctx(IPAddress.Loopback, "localhost:5234", ("Authorization", $"Bearer {ApiKeyHasher.GenerateKey()}"))),
            "A loopback caller with an unknown bearer gateway key was rescued by loopback trust");
        Check(!await InternalAllowed(trusting, anonymous, Ctx(IPAddress.Loopback, "localhost:5234", ("X-API-Key", ""))),
            "A loopback caller with an empty X-API-Key was treated as presenting no gateway credential");

        // --- Options validation ----------------------------------------------
        var validHash = ApiKeyHasher.Hash(ApiKeyHasher.GenerateKey());
        Check(GatewayAuthExtensions.Validate(new GatewayAuthOptions
        {
            ApiKeys = [new ApiKeyEntry { Name = "ok", KeyHash = validHash, Scopes = ["chat"] }]
        }).Count == 0, "Valid options reported errors");

        var invalid = GatewayAuthExtensions.Validate(new GatewayAuthOptions
        {
            ApiKeys =
            [
                new ApiKeyEntry { Name = "dup", KeyHash = validHash, Scopes = ["chat"] },
                new ApiKeyEntry { Name = "DUP", KeyHash = "abc", Scopes = ["root"] },
                new ApiKeyEntry { Name = "", KeyHash = ApiKeyHasher.Hash(ApiKeyHasher.GenerateKey()), Scopes = [] }
            ],
            Jwt = new JwtOptions { Authority = "http://idp.local", Audience = null }
        });
        Check(invalid.Any(e => e.Contains("duplicate", StringComparison.Ordinal)), "Duplicate key name not reported");
        Check(invalid.Any(e => e.Contains("KeyHash", StringComparison.Ordinal)), "Malformed hash not reported");
        Check(invalid.Any(e => e.Contains("unknown scope 'root'", StringComparison.Ordinal)), "Unknown scope not reported");
        Check(invalid.Any(e => e.Contains("Name is required", StringComparison.Ordinal)), "Missing name not reported");
        Check(invalid.Any(e => e.Contains("at least one scope", StringComparison.Ordinal)), "Empty scopes not reported");
        Check(invalid.Any(e => e.Contains("https", StringComparison.Ordinal)), "Non-https authority not reported");
        Check(invalid.Any(e => e.Contains("Audience", StringComparison.Ordinal)), "Missing audience not reported");

        // The JWT authority must be an http or https URL even when HTTPS metadata is not required: "localhost:8443"
        // parses as an absolute URI with the scheme "localhost", which the metadata client cannot fetch.
        IReadOnlyList<string> AuthorityErrors(string authority, bool requireHttps) => GatewayAuthExtensions.Validate(new GatewayAuthOptions
        {
            Jwt = new JwtOptions { Authority = authority, Audience = "toolgateway", RequireHttpsMetadata = requireHttps }
        });
        foreach (var authority in new[] { "localhost:8443", "ftp://idp.local/", "file:///C:/idp" })
        {
            Check(AuthorityErrors(authority, requireHttps: false).Any(e => e.Contains("http or https", StringComparison.Ordinal)),
                $"JWT authority '{authority}' was accepted with RequireHttpsMetadata=false");
        }
        Check(AuthorityErrors("http://idp.local/", requireHttps: false).Count == 0, "An http authority was rejected although RequireHttpsMetadata is false");
        Check(AuthorityErrors("https://idp.local/", requireHttps: true).Count == 0, "An https authority was rejected");

        // A configured self-call base address must be a loopback http or https origin: the internal credential is
        // accepted only from direct loopback connections.
        IReadOnlyList<string> SelfCallErrors(string address) =>
            GatewayAuthExtensions.Validate(new GatewayAuthOptions { SelfCallBaseAddress = address });
        foreach (var address in new[] { "https://gateway.example.com:5001", "ftp://localhost:21", "localhost:5001", "/relative", "https://localhost:5001/api" })
            Check(SelfCallErrors(address).Any(e => e.Contains("SelfCallBaseAddress", StringComparison.Ordinal)), $"SelfCallBaseAddress '{address}' was accepted");
        foreach (var address in new[] { "https://localhost:5001", "http://127.0.0.1:5234/", "https://[::1]:5001" })
            Check(SelfCallErrors(address).Count == 0, $"SelfCallBaseAddress '{address}' was rejected");

        // --- Reload validation: Auth:Enabled and Auth:Jwt changes require a restart ---
        var enabledValidator = new GatewayAuthOptionsValidator(true, null);
        Check(enabledValidator.Validate(null, new GatewayAuthOptions { Enabled = true }).Succeeded, "Unchanged Enabled=true was rejected on reload");
        var disableOnReload = enabledValidator.Validate(null, new GatewayAuthOptions { Enabled = false });
        Check(disableOnReload.Failed && disableOnReload.FailureMessage?.Contains("Enabled changed", StringComparison.Ordinal) == true,
            "Disabling auth on reload was accepted without a restart");
        var disabledValidator = new GatewayAuthOptionsValidator(false, null);
        Check(disabledValidator.Validate(null, new GatewayAuthOptions { Enabled = false }).Succeeded, "Unchanged Enabled=false was rejected on reload");
        Check(disabledValidator.Validate(null, new GatewayAuthOptions { Enabled = true }).Failed,
            "Enabling auth on reload was accepted although policies were built with auth disabled");

        var guardRequirement = new AuthConfigurationGuardRequirement();
        async Task<bool> GuardAllows(Microsoft.Extensions.Options.IOptionsMonitor<GatewayAuthOptions> monitor)
        {
            var handler = new AuthConfigurationGuardHandler(monitor,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<AuthConfigurationGuardHandler>.Instance);
            var context = new AuthorizationHandlerContext([guardRequirement], new ClaimsPrincipal(new ClaimsIdentity()), null);
            await handler.HandleAsync(context);
            return context.HasSucceeded;
        }

        Check(await GuardAllows(new StaticOptionsMonitor<GatewayAuthOptions>(new GatewayAuthOptions())), "Guard denied a valid configuration");
        Check(!await GuardAllows(new ThrowingOptionsMonitor<GatewayAuthOptions>()), "Guard allowed a request while the Auth configuration was invalid");
        var unbindable = new ThrowingOptionsMonitor<GatewayAuthOptions>(() =>
            new InvalidOperationException("Failed to convert configuration value at 'Auth:Enabled' to type 'System.Boolean'."));
        Check(!await GuardAllows(unbindable), "Guard allowed a request while the Auth configuration could not be bound");
        var unbindableInternal = new InternalAccessAuthorizationHandler(unbindable,
            new HttpContextAccessor { HttpContext = Ctx(IPAddress.Loopback, "localhost:5234") }, new GatewayCredentialFilter(jwtEnabled: false));
        var unbindableInternalContext = new AuthorizationHandlerContext([new InternalAccessRequirement()], anonymous, Ctx(IPAddress.Loopback, "localhost:5234"));
        await unbindableInternal.HandleAsync(unbindableInternalContext);
        Check(!unbindableInternalContext.HasSucceeded, "Loopback trust was granted while the Auth configuration could not be bound");
        Check(await InternalAllowed(trusting, anonymous, Ctx(IPAddress.Loopback, "localhost:5234")),
            "Trusted loopback was denied although the Auth configuration is valid");
        var invalidInternal = new InternalAccessAuthorizationHandler(new ThrowingOptionsMonitor<GatewayAuthOptions>(),
            new HttpContextAccessor { HttpContext = Ctx(IPAddress.Loopback, "localhost:5234") }, new GatewayCredentialFilter(jwtEnabled: false));
        var invalidInternalContext = new AuthorizationHandlerContext([new InternalAccessRequirement()], anonymous, Ctx(IPAddress.Loopback, "localhost:5234"));
        await invalidInternal.HandleAsync(invalidInternalContext);
        Check(!invalidInternalContext.HasSucceeded, "Loopback trust was granted while the Auth configuration was invalid");

        var startupJwt = new JwtOptions { Authority = "https://idp.example/", Audience = "toolgateway" };
        var reloadValidator = new GatewayAuthOptionsValidator(true, startupJwt);
        Check(reloadValidator.Validate(null, new GatewayAuthOptions { Jwt = new JwtOptions { Authority = " https://idp.example/ ", Audience = "toolgateway" } }).Succeeded,
            "Unchanged JWT settings were rejected on reload");
        Check(reloadValidator.Validate(null, new GatewayAuthOptions { Jwt = null }).Failed,
            "Removing Auth:Jwt on reload was accepted without a restart");
        Check(reloadValidator.Validate(null, new GatewayAuthOptions { Jwt = new JwtOptions { Authority = "https://other-idp.example/", Audience = "toolgateway" } }).Failed,
            "Changing the JWT authority on reload was accepted without a restart");
        Check(reloadValidator.Validate(null, new GatewayAuthOptions { Jwt = new JwtOptions { Authority = "https://idp.example/", Audience = "another-api" } }).Failed,
            "Changing the JWT audience on reload was accepted without a restart");
        Check(reloadValidator.Validate(null, new GatewayAuthOptions { Jwt = new JwtOptions { Authority = "https://idp.example/", Audience = "toolgateway", RequireHttpsMetadata = false } }).Failed,
            "Disabling RequireHttpsMetadata on reload was accepted without a restart");

        var noJwtValidator = new GatewayAuthOptionsValidator(true, null);
        Check(noJwtValidator.Validate(null, new GatewayAuthOptions { Jwt = new JwtOptions { Authority = "  ", Audience = "ignored" } }).Succeeded,
            "A blank authority (JWT still disabled) was treated as a JWT change");
        Check(noJwtValidator.Validate(null, new GatewayAuthOptions { Jwt = new JwtOptions { Authority = "https://idp.example/", Audience = "toolgateway" } }).Failed,
            "Enabling JWT on reload was accepted without a restart");
        var reloadWithBadKey = noJwtValidator.Validate(null, new GatewayAuthOptions
        {
            ApiKeys = [new ApiKeyEntry { Name = "reloaded", KeyHash = "not-a-hash", Scopes = ["chat"] }]
        });
        Check(reloadWithBadKey.Failed && reloadWithBadKey.FailureMessage?.Contains("KeyHash", StringComparison.Ordinal) == true,
            "An invalid API key entry was accepted on reload");

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Loopback trust, scopes, internal access, and validation behave correctly" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    private static DefaultHttpContext Ctx(IPAddress? remote, string host, params (string Name, string Value)[] headers)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = remote;
        if (!string.IsNullOrEmpty(host))
            context.Request.Host = new HostString(host);
        foreach (var (name, value) in headers)
            context.Request.Headers[name] = value;
        return context;
    }

    private static ClaimsPrincipal Principal(params (string Type, string Value)[] claims) =>
        new(new ClaimsIdentity(claims.Select(c => new Claim(c.Type, c.Value)), authenticationType: "test"));

    private static async Task<bool> InternalAllowed(GatewayAuthOptions options, ClaimsPrincipal user, HttpContext httpContext,
        bool jwtEnabled = false)
    {
        var handler = new InternalAccessAuthorizationHandler(
            new StaticOptionsMonitor<GatewayAuthOptions>(options),
            new HttpContextAccessor { HttpContext = httpContext },
            new GatewayCredentialFilter(jwtEnabled));
        var requirement = new InternalAccessRequirement();
        var context = new AuthorizationHandlerContext([requirement], user, httpContext);
        await handler.HandleAsync(context);
        return context.HasSucceeded;
    }
}
