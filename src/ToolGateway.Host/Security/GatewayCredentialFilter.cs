using ToolGateway.Host.Services;

namespace ToolGateway.Host.Security;

/// <summary>
/// Removes the gateway's own credential from requests the proxy forwards. A gateway API key or an OAuth token
/// issued for the gateway must never reach a proxied backend, and it must not take the place of the credential
/// configured for that backend in its default headers.
/// </summary>
public sealed class GatewayCredentialFilter
{
    private const string AuthorizationHeader = "Authorization";
    private const string BearerPrefix = "Bearer ";

    private readonly AccountMode? _accountMode;

    /// <summary>Creates the filter for the authentication schemes configured at startup.</summary>
    /// <param name="jwtEnabled">True when OAuth JWT bearer authentication is configured (<c>Auth:Jwt:Authority</c> set).</param>
    /// <param name="accountMode">The account worker this process runs as, whose worker key is a gateway credential; null outside account mode.</param>
    public GatewayCredentialFilter(bool jwtEnabled, AccountMode? accountMode = null)
    {
        JwtEnabled = jwtEnabled;
        _accountMode = accountMode;
    }

    /// <summary>True when OAuth JWT bearer authentication is configured.</summary>
    public bool JwtEnabled { get; }

    /// <summary>
    /// Removes the gateway credential from <paramref name="outgoing"/>: <c>X-API-Key</c> and Tailscale Serve's
    /// <c>Tailscale-User-*</c> identity headers always, and <c>Authorization</c> when <paramref name="incoming"/> used it
    /// to authenticate with the gateway. An <c>Authorization</c> header the client sent for the backend (alongside
    /// <c>X-API-Key</c>, or as a direct local caller) is kept.
    /// </summary>
    public void RemoveGatewayCredentials(HttpRequest incoming, HttpRequestMessage outgoing)
    {
        ArgumentNullException.ThrowIfNull(incoming);
        ArgumentNullException.ThrowIfNull(outgoing);

        outgoing.Headers.Remove(ApiKeyAuthenticationHandler.HeaderName);
        if (AuthorizationCarriesGatewayCredential(incoming))
            outgoing.Headers.Remove(AuthorizationHeader);

        // The identity Serve added for the gateway's sign-in is not the backend's to see, and a backend that trusts it
        // from loopback must not get one through the proxy, whoever sent it.
        foreach (var name in outgoing.Headers.NonValidated.Select(h => h.Key).Where(TailnetIdentity.IsUserHeader).ToList())
            outgoing.Headers.Remove(name);
    }

    /// <summary>
    /// True when the request attempts gateway authentication: it carries <c>X-API-Key</c>, or an <c>Authorization</c>
    /// header the gateway authenticates with (<see cref="AuthorizationCarriesGatewayCredential"/>). Any other
    /// <c>Authorization</c> header, such as Basic or a bearer token that is not a gateway key while JWT is off, is meant
    /// for a proxied backend and is not a gateway credential.
    /// </summary>
    internal bool PresentsGatewayCredential(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Headers.ContainsKey(ApiKeyAuthenticationHandler.HeaderName) || AuthorizationCarriesGatewayCredential(request);
    }

    /// <summary>
    /// True when the gateway authenticates the request with its <c>Authorization</c> header, mirroring
    /// <see cref="GatewayAuthExtensions.SelectScheme"/>: <c>X-API-Key</c> takes precedence; otherwise a bearer
    /// gateway key or an account worker's key goes to the API key handler and, with JWT enabled, any other bearer
    /// token to JWT validation.
    /// </summary>
    internal bool AuthorizationCarriesGatewayCredential(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Headers.ContainsKey(ApiKeyAuthenticationHandler.HeaderName))
            return false;

        return IsGatewayAuthorization(request.Headers.Authorization.ToString());
    }

    /// <summary>
    /// True when an <c>Authorization</c> value is one the gateway authenticates with when no <c>X-API-Key</c> is sent:
    /// a bearer gateway key, an account worker's key, or, with JWT enabled, any bearer token.
    /// </summary>
    internal bool IsGatewayAuthorization(string? authorization)
    {
        if (_accountMode?.IsWorkerAuthorization(authorization) == true)
            return true;

        if (authorization is null || !authorization.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
            return false;

        return JwtEnabled || ApiKeyHasher.IsGatewayKey(authorization[BearerPrefix.Length..].Trim());
    }
}
