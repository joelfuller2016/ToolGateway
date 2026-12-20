using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace ToolGateway.Host.Security;

/// <summary>Requires the caller to hold a specific scope (admin satisfies any scope).</summary>
public sealed class ScopeRequirement : IAuthorizationRequirement
{
    /// <summary>Creates a requirement for <paramref name="scope"/>.</summary>
    public ScopeRequirement(string scope)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        Scope = scope;
    }

    /// <summary>The required scope.</summary>
    public string Scope { get; }
}

/// <summary>
/// Requirement for internal surfaces (<c>/api</c>, <c>/proxy</c>, dashboard): the admin scope,
/// or — when enabled — a direct loopback caller that presented no gateway credential.
/// </summary>
public sealed class InternalAccessRequirement : IAuthorizationRequirement;

/// <summary>
/// Requirement present in every gateway policy: the current <c>Auth</c> configuration must be valid.
/// A reload that fails validation (including changes to settings applied only at startup) makes every
/// protected request fail closed until the gateway is restarted or the configuration is restored.
/// </summary>
public sealed class AuthConfigurationGuardRequirement : IAuthorizationRequirement;

/// <summary>Succeeds <see cref="ScopeRequirement"/> when the user holds the scope.</summary>
public sealed class ScopeAuthorizationHandler : AuthorizationHandler<ScopeRequirement>
{
    /// <inheritdoc />
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, ScopeRequirement requirement)
    {
        if (ScopeEvaluator.HasScope(context.User, requirement.Scope))
            context.Succeed(requirement);

        return Task.CompletedTask;
    }
}

/// <summary>Succeeds <see cref="InternalAccessRequirement"/> for admins and trusted local callers.</summary>
public sealed class InternalAccessAuthorizationHandler : AuthorizationHandler<InternalAccessRequirement>
{
    private readonly IOptionsMonitor<GatewayAuthOptions> _options;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly GatewayCredentialFilter _credentials;

    /// <summary>Creates the handler.</summary>
    public InternalAccessAuthorizationHandler(
        IOptionsMonitor<GatewayAuthOptions> options,
        IHttpContextAccessor httpContextAccessor,
        GatewayCredentialFilter credentials)
    {
        _options = options;
        _httpContextAccessor = httpContextAccessor;
        _credentials = credentials;
    }

    /// <inheritdoc />
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        InternalAccessRequirement requirement)
    {
        if (ScopeEvaluator.HasScope(context.User, GatewayScopes.Admin))
        {
            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        // An invalid reloaded configuration grants nothing; AuthConfigurationGuardHandler reports it.
        if (!AuthConfigurationGuardHandler.TryGetCurrent(_options, out var options, out _) ||
            !options.TrustLoopbackForInternal)
        {
            return Task.CompletedTask;
        }

        var httpContext = context.Resource as HttpContext ?? _httpContextAccessor.HttpContext;
        if (httpContext is null)
            return Task.CompletedTask;

        // A caller that attempts gateway authentication is judged on that credential alone: an invalid or
        // under-scoped key or token must not be rescued by the loopback exemption. An Authorization header meant for
        // a proxied backend (Basic, or a bearer token the gateway does not read) is not such an attempt.
        if (_credentials.PresentsGatewayCredential(httpContext.Request))
            return Task.CompletedTask;

        if (LoopbackTrust.IsTrustedLoopback(httpContext))
            context.Succeed(requirement);

        return Task.CompletedTask;
    }
}

/// <summary>
/// Succeeds <see cref="AuthConfigurationGuardRequirement"/> only while the current <see cref="GatewayAuthOptions"/>
/// pass validation; otherwise fails the authorization so the request is challenged or forbidden.
/// </summary>
public sealed class AuthConfigurationGuardHandler : AuthorizationHandler<AuthConfigurationGuardRequirement>
{
    private readonly IOptionsMonitor<GatewayAuthOptions> _options;
    private readonly ILogger<AuthConfigurationGuardHandler> _logger;

    /// <summary>Creates the handler.</summary>
    public AuthConfigurationGuardHandler(IOptionsMonitor<GatewayAuthOptions> options, ILogger<AuthConfigurationGuardHandler> logger)
    {
        _options = options;
        _logger = logger;
    }

    /// <inheritdoc />
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        AuthConfigurationGuardRequirement requirement)
    {
        if (TryGetCurrent(_options, out _, out var error))
        {
            context.Succeed(requirement);
        }
        else
        {
            _logger.LogWarning("Denying request: the current Auth configuration is invalid or requires a restart ({Error})", error);
            context.Fail(new AuthorizationFailureReason(this, "Auth configuration is invalid; restart the gateway or restore the previous settings."));
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Reads the current options, returning false (with the error message) when the current configuration is
    /// rejected: it fails validation, or a value cannot be converted while binding (for example a non-boolean
    /// <c>Auth:Enabled</c>), which the binder reports before validation runs.
    /// </summary>
    internal static bool TryGetCurrent(IOptionsMonitor<GatewayAuthOptions> monitor, out GatewayAuthOptions options, out string? error)
    {
        try
        {
            options = monitor.CurrentValue;
            error = null;
            return true;
        }
        catch (OptionsValidationException ex)
        {
            options = null!;
            error = ex.Message;
            return false;
        }
        catch (InvalidOperationException ex)
        {
            options = null!;
            error = ex.Message;
            return false;
        }
    }
}
