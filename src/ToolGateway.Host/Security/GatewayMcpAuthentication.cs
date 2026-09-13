using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace ToolGateway.Host.Security;

/// <summary>Retains the deployed MCP credential without granting gateway admin or chat access.</summary>
public sealed class GatewayMcpAuthentication(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    GatewayMcpCredential credential) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "GatewayMcp";
    public const string PolicyName = "gateway-mcp";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization;
        if (header.Count != 1 || !header.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(AuthenticateResult.NoResult());

        var token = header.ToString()[7..].Trim();
        if (token.Length == 0 || !credential.Matches(token))
            return Task.FromResult(AuthenticateResult.Fail("Invalid MCP credential."));

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "mcp-client")], SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer";
        return Task.CompletedTask;
    }
}

/// <summary>The startup credential is hashed once; rotation requires a host restart.</summary>
public sealed class GatewayMcpCredential
{
    private readonly byte[] _hash;

    public GatewayMcpCredential(string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        _hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
    }

    public bool Matches(string token) => CryptographicOperations.FixedTimeEquals(
        _hash, SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

public static class GatewayMcpAuthenticationExtensions
{
    public static IServiceCollection AddGatewayMcpAuthentication(this IServiceCollection services, string token)
    {
        services.AddSingleton(new GatewayMcpCredential(token));
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, GatewayMcpAuthentication>(
            GatewayMcpAuthentication.SchemeName, _ => { });
        services.AddAuthorization(options => options.AddPolicy(GatewayMcpAuthentication.PolicyName,
            policy => policy.AddAuthenticationSchemes(GatewayMcpAuthentication.SchemeName)
                .RequireAuthenticatedUser().AddRequirements(new AuthConfigurationGuardRequirement())));
        return services;
    }
}
