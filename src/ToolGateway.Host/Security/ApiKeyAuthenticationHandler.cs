using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Security;

/// <summary>Options for <see cref="ApiKeyAuthenticationHandler"/> (no settings beyond the defaults).</summary>
public sealed class ApiKeyAuthenticationSchemeOptions : AuthenticationSchemeOptions;

/// <summary>
/// Authenticates requests carrying a gateway API key in the <c>X-API-Key</c> header or as
/// <c>Authorization: Bearer tgk_…</c>, verified against the hashed keys in <see cref="GatewayAuthOptions"/>.
/// The gateway's own <see cref="GatewayInternalCredential"/> is accepted from direct loopback callers only. An account
/// worker (<see cref="AccountMode"/>) also accepts its worker key, sent as <c>Authorization: Bearer</c>. A request
/// with no gateway credential can be a tailnet user that Tailscale Serve signed in (<see cref="TailnetIdentity"/>).
/// </summary>
public sealed class ApiKeyAuthenticationHandler : AuthenticationHandler<ApiKeyAuthenticationSchemeOptions>
{
    /// <summary>Authentication scheme name.</summary>
    public const string SchemeName = "ApiKey";

    /// <summary>Header that carries the API key.</summary>
    public const string HeaderName = "X-API-Key";

    /// <summary>Principal name for requests that carry an account worker's key: the account portal's requests.</summary>
    public const string AccountPortalPrincipalName = "account-portal";

    private const string BearerPrefix = "Bearer ";

    private readonly IOptionsMonitor<GatewayAuthOptions> _authOptions;
    private readonly GatewayInternalCredential _internalCredential;
    private readonly AccountMode? _accountMode;
    private readonly GatewayCredentialFilter? _credentials;

    /// <summary>Creates the handler.</summary>
    /// <param name="accountMode">The account worker this process runs as, or null outside account mode.</param>
    /// <param name="credentials">
    /// Tells which requests carry a gateway credential, for tailnet sign-in (<see cref="TailnetIdentity"/>), which is
    /// never accepted without it. <see cref="GatewayAuthExtensions.AddGatewayAuth"/> registers it.
    /// </param>
    public ApiKeyAuthenticationHandler(
        IOptionsMonitor<ApiKeyAuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        IOptionsMonitor<GatewayAuthOptions> authOptions,
        GatewayInternalCredential internalCredential,
        AccountMode? accountMode = null,
        GatewayCredentialFilter? credentials = null)
        : base(options, logger, encoder)
    {
        _authOptions = authOptions;
        _internalCredential = internalCredential;
        _accountMode = accountMode;
        _credentials = credentials;
    }

    /// <inheritdoc />
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        // An account worker's key arrives as a bearer token that need not start with tgk_, checked exactly as the
        // worker's own middleware checks it. As with every credential, X-API-Key takes precedence.
        var workerKey = _accountMode is not null && !Request.Headers.ContainsKey(HeaderName) &&
            _accountMode.IsWorkerAuthorization(Request.Headers.Authorization.ToString());
        var presented = workerKey ? null : ExtractKey(Request);
        if (presented is null && !workerKey)
            return Task.FromResult(AuthenticateTailnetUser());

        // A reloaded configuration that fails validation authenticates nobody (fail closed, no 500).
        if (!AuthConfigurationGuardHandler.TryGetCurrent(_authOptions, out var authOptions, out _))
            return Task.FromResult(AuthenticateResult.Fail("Authentication configuration is invalid; restart the gateway or restore the previous settings."));

        // The worker key is the account portal's credential for this worker. Admin here is bounded by the worker's
        // route filter (AccountMode.RouteAllowed), which runs before authentication.
        if (workerKey)
            return Task.FromResult(AuthenticateResult.Success(AccountPortalTicket(_accountMode!.Id)));

        // The gateway's own calls to its API carry the internal credential (GatewaySelfCallHandler). They come from
        // this process over loopback, so the credential is accepted only on a direct loopback connection.
        if (_internalCredential.Matches(presented) && LoopbackTrust.IsTrustedLoopback(Context))
            return Task.FromResult(AuthenticateResult.Success(InternalTicket()));

        // Check every entry so the time taken does not reveal which (if any) entry matched.
        ApiKeyEntry? match = null;
        foreach (var entry in authOptions.ApiKeys)
        {
            if (ApiKeyHasher.Verify(presented, entry.KeyHash) && match is null)
                match = entry;
        }

        if (match is null)
            return Task.FromResult(AuthenticateResult.Fail("Invalid API key."));
        if (!match.Enabled)
            return Task.FromResult(AuthenticateResult.Fail("API key is disabled."));

        var now = (Options.TimeProvider ?? TimeProvider.System).GetUtcNow();
        if (match.ExpiresAt is { } expiresAt && expiresAt <= now)
            return Task.FromResult(AuthenticateResult.Fail("API key has expired."));

        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, match.Name),
            new(ClaimTypes.NameIdentifier, $"apikey:{match.Name}")
        };
        claims.AddRange(match.Scopes
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.Ordinal)
            .Select(s => new Claim(GatewayScopes.ScopeClaimType, s)));

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }

    /// <inheritdoc />
    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        if (Response.HasStarted)
            return;

        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer realm=\"ToolGateway\"";
        await Response.WriteAsJsonAsync(ErrorBody(
            "Missing or invalid credentials. Send an API key in X-API-Key or an Authorization: Bearer token.",
            "authentication_error"), Context.RequestAborted);
    }

    /// <inheritdoc />
    protected override async Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        if (Response.HasStarted)
            return;

        Response.StatusCode = StatusCodes.Status403Forbidden;
        await Response.WriteAsJsonAsync(ErrorBody(
            "The presented credentials do not grant the scope required for this endpoint.",
            "permission_error"), Context.RequestAborted);
    }

    /// <summary>
    /// Returns the API key presented on the request, or null when none is present.
    /// Non-gateway bearer tokens (e.g. OAuth JWTs) are ignored.
    /// </summary>
    internal static string? ExtractKey(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Headers.TryGetValue(HeaderName, out var headerValues))
        {
            var value = headerValues.ToString().Trim();
            return value.Length == 0 ? null : value;
        }

        var authorization = request.Headers.Authorization.ToString();
        if (authorization.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var token = authorization[BearerPrefix.Length..].Trim();
            if (ApiKeyHasher.IsGatewayKey(token))
                return token;
        }

        return null;
    }

    // A request without a gateway credential: a tailnet user that Tailscale Serve signed in, when Auth:Tailnet lists the
    // login. Anything else stays unauthenticated, as before, and never fails. Requests without the identity header take
    // the same path as before the setting existed.
    private AuthenticateResult AuthenticateTailnetUser()
    {
        if (_credentials is null || !Request.Headers.ContainsKey(TailnetIdentity.LoginHeader) ||
            !AuthConfigurationGuardHandler.TryGetCurrent(_authOptions, out var authOptions, out _) ||
            TailnetIdentity.TrustedLogin(Context, authOptions.Tailnet, _credentials) is not { } login)
        {
            return AuthenticateResult.NoResult();
        }

        return AuthenticateResult.Success(TailnetIdentity.Ticket(login, SchemeName));
    }

    // The internal admin principal for the gateway's own calls to its API.
    private static AuthenticationTicket InternalTicket()
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, GatewayInternalCredential.PrincipalName),
            new Claim(ClaimTypes.NameIdentifier, $"internal:{GatewayInternalCredential.PrincipalName}"),
            new Claim(GatewayScopes.ScopeClaimType, GatewayScopes.Admin)
        ], SchemeName);
        return new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);
    }

    // The account portal's principal on an account worker.
    private static AuthenticationTicket AccountPortalTicket(string accountId)
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, AccountPortalPrincipalName),
            new Claim(ClaimTypes.NameIdentifier, $"account:{accountId}"),
            new Claim(GatewayScopes.ScopeClaimType, GatewayScopes.Admin)
        ], SchemeName);
        return new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);
    }

    // OpenAI-style error envelope so /v1 clients surface the message correctly.
    private static object ErrorBody(string message, string type) =>
        new { error = new { message, type } };
}
