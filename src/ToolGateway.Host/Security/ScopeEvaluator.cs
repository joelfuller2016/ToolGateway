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
    /// True when an authenticated <paramref name="user"/> holds <paramref name="scope"/>.
    /// The <see cref="GatewayScopes.Admin"/> scope satisfies every scope.
    /// </summary>
    public static bool HasScope(ClaimsPrincipal? user, string scope)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);

        if (user is null || !user.Identities.Any(i => i.IsAuthenticated))
            return false;

        foreach (var claim in user.Claims)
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

        return false;
    }
}
