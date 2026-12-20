namespace ToolGateway.Host.Security;

/// <summary>
/// Scope names granted to API keys or carried in OAuth access tokens, and the
/// authorization policy names built from them.
/// </summary>
public static class GatewayScopes
{
    /// <summary>Full administrative access to internal surfaces (<c>/api</c>, <c>/proxy</c>).</summary>
    public const string Admin = "gateway.admin";

    /// <summary>List and invoke tools directly.</summary>
    public const string ToolsInvoke = "tools.invoke";

    /// <summary>Use the OpenAI-compatible chat completion surface (<c>/v1/chat/completions</c>).</summary>
    public const string Chat = "chat";

    /// <summary>All scopes recognized by the gateway.</summary>
    public static readonly IReadOnlySet<string> All =
        new HashSet<string>(StringComparer.Ordinal) { Admin, ToolsInvoke, Chat };

    /// <summary>Policy for internal surfaces: admin scope or a trusted loopback caller.</summary>
    public const string InternalPolicy = ToolGateway.Contracts.GatewayPolicyNames.Internal;

    /// <summary>Policy for tool listing and invocation.</summary>
    public const string ToolsPolicy = ToolGateway.Contracts.GatewayPolicyNames.Tools;

    /// <summary>Policy for chat completions.</summary>
    public const string ChatPolicy = ToolGateway.Contracts.GatewayPolicyNames.Chat;

    /// <summary>Claim type used for scopes issued by the API key handler.</summary>
    public const string ScopeClaimType = "scope";
}
