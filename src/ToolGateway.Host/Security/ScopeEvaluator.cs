using System.Security.Claims;

namespace ToolGateway.Host.Security;

/// <summary>
/// Evaluates scopes carried by API-key principals and OAuth access tokens.
/// </summary>
public static class ScopeEvaluator
{
    // "scope" (RFC 8693 / most IdPs, space-delimited), "scp" (Entra ID, may repeat),
    // and the long-form claim type produced when inbound claim mapping is left on.
    private static readonly HashSet<string> ScopeClaimTypes = new(StringComparer.Ordinal)
    {
        GatewayScopes.ScopeClaimType,
        "scp",
        "http://schemas.microsoft.com/identity/claims/scope"
    };

    /// <summary>
    /// True when an authenticated identity of <paramref name="user"/> holds <paramref name="scope"/>.
    /// The <see cref="GatewayScopes.Admin"/> scope satisfies every scope.
    /// </summary>
    /// <remarks>
    /// Only claims from authenticated identities are considered: a principal can carry additional
    /// unauthenticated identities (for example from middleware), and their claims must never grant access.
    /// </remarks>
    public static bool HasScope(ClaimsPrincipal? user, string scope)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);

        if (user is null)
            return false;

        foreach (var identity in user.Identities)
        {
            if (!identity.IsAuthenticated)
                continue;

            foreach (var claim in identity.Claims)
            {
                if (!ScopeClaimTypes.Contains(claim.Type))
                    continue;

                foreach (var value in claim.Value.Split(' ',
                             StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (string.Equals(value, scope, StringComparison.Ordinal) ||
                        string.Equals(value, GatewayScopes.Admin, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }
}
