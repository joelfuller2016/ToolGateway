namespace ToolGateway.Host.Security;

/// <summary>
/// Configuration for gateway authentication, bound from the <c>Auth</c> section.
/// </summary>
/// <remarks>
/// Two credential types are accepted:
/// <list type="bullet">
///   <item>Gateway API keys (<c>tgk_…</c>) sent as <c>X-API-Key</c> or <c>Authorization: Bearer</c>.
///   Only SHA-256 hashes are stored in configuration; plaintext keys are shown once by
///   <c>dotnet run -- generate-api-key</c>.</item>
///   <item>OAuth 2.0 / OIDC access tokens (JWT) from the configured <see cref="JwtOptions.Authority"/>.</item>
/// </list>
/// A request with neither can be signed in as a tailnet user through Tailscale Serve when <see cref="Tailnet"/> allows it.
/// </remarks>
public sealed class GatewayAuthOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Auth";

    /// <summary>
    /// When false, every endpoint is open (the pre-auth behavior). Intended only for isolated
    /// development machines; defaults to true.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// When true, requests that originate from the loopback interface <em>and</em> carry no
    /// forwarding headers are treated as the local operator for internal surfaces
    /// (<c>/api</c>, <c>/proxy</c>, dashboard). Never applies to public surfaces such as <c>/v1</c>.
    /// </summary>
    /// <remarks>
    /// Defaults to false (secure by default). The <c>Host</c> header and the absence of forwarding
    /// headers are client-influenced, so a reverse proxy configured to rewrite <c>Host</c> to
    /// <c>localhost</c> and strip forwarding headers could make remote traffic look local. Enable this
    /// only on hosts where internal paths are never published through a proxy or tunnel; the shipped
    /// <c>appsettings.json</c> enables it for local development, and a warning is logged at startup.
    /// </remarks>
    public bool TrustLoopbackForInternal { get; set; }

    /// <summary>Hashed API keys accepted by the gateway.</summary>
    public List<ApiKeyEntry> ApiKeys { get; set; } = [];

    /// <summary>Optional OAuth 2.0 / OIDC JWT bearer settings. Null or empty authority disables JWT.</summary>
    public JwtOptions? Jwt { get; set; }

    /// <summary>
    /// Optional base address for the gateway's own calls to its API (the <c>ToolGateway.Self</c> client), for listener
    /// setups the automatic choice cannot serve, such as HTTPS on a wildcard address with a certificate that does not
    /// cover <c>localhost</c>. It must be an absolute http or https URL with a loopback host, on one of the gateway's
    /// own ports and with a name the certificate covers. When unset, the gateway picks an explicitly bound loopback
    /// listener, then an HTTP wildcard listener, then an HTTPS wildcard listener.
    /// </summary>
    public string? SelfCallBaseAddress { get; set; }

    /// <summary>
    /// Optional sign-in of tailnet users who reach the gateway through Tailscale Serve. Off unless
    /// <see cref="TailnetOptions.AllowedLogins"/> is set; see <see cref="TailnetIdentity"/> for the rule.
    /// </summary>
    public TailnetOptions? Tailnet { get; set; }
}

/// <summary>
/// Tailnet sign-in: a request that Tailscale Serve forwards with a listed tailnet user's identity is that user, with
/// the <see cref="GatewayScopes.Admin"/> scope (<see cref="TailnetIdentity"/>).
/// </summary>
public sealed class TailnetOptions
{
    /// <summary>
    /// Tailnet login names (the <c>Tailscale-User-Login</c> value, such as <c>user@example.com</c>), matched ignoring
    /// case. Empty, the default, turns tailnet sign-in off.
    /// </summary>
    public List<string> AllowedLogins { get; set; } = [];

    /// <summary>
    /// The exact <c>Host</c> values of the gateway's Tailscale Serve address as browsers send them, port included
    /// (for example <c>machine.tailnet.ts.net:8449</c>), matched ignoring case. Required with <see cref="AllowedLogins"/>.
    /// </summary>
    public List<string> Hosts { get; set; } = [];
}

/// <summary>
/// A single API key credential. The plaintext key is never stored.
/// </summary>
public sealed class ApiKeyEntry
{
    /// <summary>Human-readable name identifying the client (used as the principal name and in logs).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Lowercase hex SHA-256 hash of the plaintext key.</summary>
    public string KeyHash { get; set; } = string.Empty;

    /// <summary>Scopes granted to this key (see <see cref="GatewayScopes"/>).</summary>
    public List<string> Scopes { get; set; } = [];

    /// <summary>When false the key is rejected without being deleted from configuration.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Optional UTC expiry; the key is rejected after this instant.</summary>
    public DateTimeOffset? ExpiresAt { get; set; }
}

/// <summary>
/// OAuth 2.0 / OIDC JWT bearer validation settings.
/// </summary>
public sealed class JwtOptions
{
    /// <summary>Issuer / authority URL used for OIDC discovery (e.g. <c>https://login.example.com/</c>).</summary>
    public string? Authority { get; set; }

    /// <summary>Expected <c>aud</c> claim value.</summary>
    public string? Audience { get; set; }

    /// <summary>Require HTTPS metadata endpoints; only disable for local identity providers.</summary>
    public bool RequireHttpsMetadata { get; set; } = true;
}
