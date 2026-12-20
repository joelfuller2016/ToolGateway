namespace ToolGateway.Contracts;

/// <summary>
/// Authorization policy names registered by the gateway host. Plugins reference these when
/// mapping endpoints so they can require a scope without depending on the host assembly.
/// </summary>
public static class GatewayPolicyNames
{
    /// <summary>Internal surfaces: <c>gateway.admin</c> scope or a direct local caller.</summary>
    public const string Internal = "gateway-internal";

    /// <summary>Tool listing and invocation: <c>tools.invoke</c> scope.</summary>
    public const string Tools = "gateway-tools";

    /// <summary>OpenAI-compatible chat completions: <c>chat</c> scope.</summary>
    public const string Chat = "gateway-chat";
}
