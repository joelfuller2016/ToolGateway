using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// Validates real signed JWTs through ASP.NET Core's <see cref="JwtBearerHandler"/> using the exact
/// options produced by <see cref="GatewayAuthExtensions.ConfigureJwtBearer"/> and finalized by the
/// framework's own <see cref="JwtBearerPostConfigureOptions"/>. OIDC discovery is replaced by a static
/// configuration holding a locally generated RSA signing key.
/// </summary>
public sealed class JwtBearerValidationTest : IPluginTest<ProxyGatewayMarker>
{
    private const string Issuer = "https://idp.toolgateway.test/";
    private const string Audience = "toolgateway";

    public string TestName => "auth-jwt-bearer-validation";
    public string Description => "Validates signed JWTs: valid token, wrong audience/issuer/key, expired, unsigned, and scope/scp claims";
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

        using var rsa = RSA.Create(2048);
        using var otherRsa = RSA.Create(2048);
        var signingKey = new RsaSecurityKey(rsa) { KeyId = "gateway-test" };
        var foreignKey = new RsaSecurityKey(otherRsa) { KeyId = "gateway-test" };

        var now = DateTime.UtcNow;

        // 1. Valid token with space-delimited scope claim
        var valid = await AuthenticateAsync(signingKey,
            Token(signingKey, Issuer, Audience, now.AddMinutes(-1), now.AddMinutes(10), ("scope", "chat tools.invoke"), ("sub", "client-1")));
        Check(valid.Succeeded, $"Valid JWT was rejected: {valid.Failure?.Message}");
        if (valid.Succeeded)
        {
            Check(valid.Principal!.FindFirst("sub")?.Value == "client-1", "sub claim was not preserved (inbound claim mapping should be off)");
            Check(ScopeEvaluator.HasScope(valid.Principal, GatewayScopes.Chat), "scope claim did not grant 'chat'");
            Check(ScopeEvaluator.HasScope(valid.Principal, GatewayScopes.ToolsInvoke), "scope claim did not grant 'tools.invoke'");
            Check(!ScopeEvaluator.HasScope(valid.Principal, GatewayScopes.Admin), "Non-admin token reported admin");
        }

        // 2. Entra-style scp claim
        var scp = await AuthenticateAsync(signingKey,
            Token(signingKey, Issuer, Audience, now.AddMinutes(-1), now.AddMinutes(10), ("scp", "chat")));
        Check(scp.Succeeded && ScopeEvaluator.HasScope(scp.Principal, GatewayScopes.Chat),
            $"scp claim did not authenticate and grant 'chat': {scp.Failure?.Message}");

        // 3. Wrong audience
        var wrongAudience = await AuthenticateAsync(signingKey,
            Token(signingKey, Issuer, "some-other-api", now.AddMinutes(-1), now.AddMinutes(10), ("scope", "chat")));
        Check(!wrongAudience.Succeeded, "JWT for a different audience was accepted");

        // 4. Wrong issuer
        var wrongIssuer = await AuthenticateAsync(signingKey,
            Token(signingKey, "https://evil.example/", Audience, now.AddMinutes(-1), now.AddMinutes(10), ("scope", "chat")));
        Check(!wrongIssuer.Succeeded, "JWT from a different issuer was accepted");

        // 5. Expired (beyond default clock skew)
        var expired = await AuthenticateAsync(signingKey,
            Token(signingKey, Issuer, Audience, now.AddHours(-2), now.AddHours(-1), ("scope", "chat")));
        Check(!expired.Succeeded, "Expired JWT was accepted");

        // 6. Signed by a key the issuer does not publish
        var forged = await AuthenticateAsync(signingKey,
            Token(foreignKey, Issuer, Audience, now.AddMinutes(-1), now.AddMinutes(10), ("scope", "gateway.admin")));
        Check(!forged.Succeeded, "JWT signed with an unpublished key was accepted");

        // 7. Unsigned token (alg=none)
        var unsigned = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = Audience,
            NotBefore = now.AddMinutes(-1),
            Expires = now.AddMinutes(10),
            Claims = new Dictionary<string, object> { ["scope"] = "gateway.admin" }
        });
        var none = await AuthenticateAsync(signingKey, unsigned);
        Check(!none.Succeeded, "Unsigned JWT was accepted");

        // 8. No token -> NoResult
        var missing = await AuthenticateAsync(signingKey, token: null);
        Check(missing.None, "Request without a bearer token did not produce NoResult");

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "JWT validation accepts valid tokens and rejects wrong audience, issuer, key, expiry, and unsigned tokens" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    private static string Token(SecurityKey key, string issuer, string audience, DateTime notBefore, DateTime expires,
        params (string Type, string Value)[] claims) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            IssuedAt = notBefore,
            NotBefore = notBefore,
            Expires = expires,
            Claims = claims.ToDictionary(c => c.Type, c => (object)c.Value),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256)
        });

    private static async Task<AuthenticateResult> AuthenticateAsync(SecurityKey publishedKey, string? token)
    {
        var options = new JwtBearerOptions();
        GatewayAuthExtensions.ConfigureJwtBearer(options, new JwtOptions { Authority = Issuer, Audience = Audience });

        // Supply the OIDC configuration statically (no network), then let the framework's own
        // post-configure step derive the configuration manager and valid audience exactly as it does
        // for the registered scheme at runtime.
        var configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
        configuration.SigningKeys.Add(publishedKey);
        options.Configuration = configuration;
        new JwtBearerPostConfigureOptions().PostConfigure(JwtBearerDefaults.AuthenticationScheme, options);

        var handler = new JwtBearerHandler(
            new StaticOptionsMonitor<JwtBearerOptions>(options),
            NullLoggerFactory.Instance,
            UrlEncoder.Default);

        var context = new DefaultHttpContext();
        if (token is not null)
            context.Request.Headers.Authorization = $"Bearer {token}";

        await handler.InitializeAsync(
            new AuthenticationScheme(JwtBearerDefaults.AuthenticationScheme, null, typeof(JwtBearerHandler)),
            context);
        return await handler.AuthenticateAsync();
    }
}
