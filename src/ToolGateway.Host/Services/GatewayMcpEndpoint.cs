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

    /// <summary>Returns the configured key, or null when MCP is not configured and the endpoint stays off.</summary>
    public static string? ReadApiKey(IConfiguration configuration)
    {
        var configured = configuration[ApiKeySetting];
        return string.IsNullOrWhiteSpace(configured) ? null : configured;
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
    /// Maps the MCP endpoint at <see cref="Route"/>. A request under it without
    /// <c>Authorization: Bearer {apiKey}</c> gets 401 before it reaches the MCP handler.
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
        app.MapMcp(Route);
    }
}
