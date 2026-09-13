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
/// or — when enabled — a direct loopback caller that presented no credentials.
/// </summary>
public sealed class InternalAccessRequirement : IAuthorizationRequirement;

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

    /// <summary>Creates the handler.</summary>
    public InternalAccessAuthorizationHandler(
        IOptionsMonitor<GatewayAuthOptions> options,
        IHttpContextAccessor httpContextAccessor)
    {
        _options = options;
        _httpContextAccessor = httpContextAccessor;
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

        if (!_options.CurrentValue.TrustLoopbackForInternal)
            return Task.CompletedTask;

        var httpContext = context.Resource as HttpContext ?? _httpContextAccessor.HttpContext;
        if (httpContext is null)
            return Task.CompletedTask;

        // A caller that presented credentials is judged on those credentials alone: an invalid
        // or under-scoped key must not be rescued by the loopback exemption.
        if (ApiKeyAuthenticationHandler.HasCredentials(httpContext.Request))
            return Task.CompletedTask;

        if (LoopbackTrust.IsTrustedLoopback(httpContext))
            context.Succeed(requirement);

        return Task.CompletedTask;
    }
}
