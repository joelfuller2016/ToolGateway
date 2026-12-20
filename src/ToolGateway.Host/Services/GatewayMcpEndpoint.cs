using System.Security.Cryptography;
using System.Text;

namespace ToolGateway.Host.Services;

/// <summary>
/// Wiring for the opt-in MCP endpoint, shared by Program.cs and the MCP tests: reads the key,
/// registers the read-only tools and maps <see cref="Route"/> behind a bearer-token check.
/// </summary>
public static class GatewayMcpEndpoint
{
    /// <summary>Configuration key of the bearer secret (environment variable <c>Mcp__ApiKey</c>).</summary>
    public const string ApiKeySetting = "Mcp:ApiKey";

    /// <summary>Route prefix of the MCP endpoint; every request under it needs the bearer secret.</summary>
    public const string Route = "/mcp";

    /// <summary>Fewest characters an accepted key has, after trimming.</summary>
    public const int MinimumApiKeyLength = 32;

    /// <summary>Fewest different characters an accepted key has.</summary>
    public const int MinimumDistinctCharacters = 8;

    /// <summary>
    /// Reads <see cref="ApiKeySetting"/>. Returns null when it is not set, so the endpoint stays off. Otherwise
    /// returns the value without surrounding whitespace (such as a secret file's trailing newline), the same way
    /// the bearer token is compared, or throws when what remains is empty, weak or holds whitespace, so the host
    /// stops at startup. The error never includes the value.
    /// </summary>
    public static string? ReadApiKey(IConfiguration configuration)
    {
        var configured = configuration[ApiKeySetting];
        if (configured is null)
            return null;

        var key = configured.Trim();
        if (key.Length == 0)
            throw new InvalidOperationException(
                $"{ApiKeySetting} is set but empty. Remove the setting to keep the MCP endpoint off, or set it to a random secret of at least {MinimumApiKeyLength} characters.");
        if (key.Length < MinimumApiKeyLength || key.Distinct().Count() < MinimumDistinctCharacters || key.Any(char.IsWhiteSpace))
            throw new InvalidOperationException(
                $"{ApiKeySetting} must be a random secret of at least {MinimumApiKeyLength} characters, with at least {MinimumDistinctCharacters} different characters and no whitespace inside. Remove the setting to keep the MCP endpoint off.");
        return key;
    }

    /// <summary>Registers the stateless Streamable HTTP MCP server and its read-only tools.</summary>
    public static IServiceCollection AddGatewayMcp(this IServiceCollection services)
    {
        services.AddMcpServer(options =>
                options.ServerInstructions = "Use gateway_plugins to discover capabilities and lifecycle status. Registered plugins may be disabled. This MCP surface exposes read-only status and instructions; it does not authorize plugin installation, shell commands, or external actions.")
            .WithHttpTransport(options => options.Stateless = true)
            .WithTools<GatewayMcpTools>();
        return services;
    }

    /// <summary>
    /// Maps the MCP endpoint at <see cref="Route"/>. Call it before <c>UseAuthentication</c>: a request under the
    /// route without <c>Authorization: Bearer {apiKey}</c> gets 401 before gateway authentication runs. The endpoint
    /// is exempt from the gateway's default authorization policy, because that key, checked first, is its credential.
    /// </summary>
    public static void MapGatewayMcp(this WebApplication app, string apiKey)
    {
        var expectedTokenHash = SHA256.HashData(Encoding.UTF8.GetBytes(apiKey));
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments(Route))
            {
                var authorization = context.Request.Headers.Authorization.ToString();
                var token = authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                    ? authorization[7..].Trim() : "";
                if (!CryptographicOperations.FixedTimeEquals(
                        SHA256.HashData(Encoding.UTF8.GetBytes(token)), expectedTokenHash))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    context.Response.Headers.WWWAuthenticate = "Bearer";
                    return;
                }
            }
            await next(context);
        });
        // The MCP key is not a gateway credential, so without this exemption the default (fallback) policy would
        // also demand a gateway key or a trusted local caller. It covers only the MCP endpoint.
        app.MapMcp(Route).AllowAnonymous();
    }
}
