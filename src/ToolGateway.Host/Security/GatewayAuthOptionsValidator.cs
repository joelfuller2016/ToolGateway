using Microsoft.Extensions.Options;

namespace ToolGateway.Host.Security;

/// <summary>
/// Validates <see cref="GatewayAuthOptions"/> whenever the options are bound, including after a
/// configuration reload, using the same rules enforced at startup.
/// </summary>
/// <remarks>
/// JWT bearer validation (issuer discovery, audience, scheme selection) is configured once at startup.
/// A reload that adds, removes, or changes <c>Auth:Jwt</c> therefore cannot be applied safely at runtime —
/// removing a compromised issuer must not leave its tokens accepted — so such a reload fails validation,
/// which makes authentication fail closed until the gateway is restarted with the new settings.
/// </remarks>
internal sealed class GatewayAuthOptionsValidator : IValidateOptions<GatewayAuthOptions>
{
    private readonly JwtOptions? _startupJwt;

    /// <summary>Creates the validator with the JWT settings the host started with.</summary>
    public GatewayAuthOptionsValidator(JwtOptions? startupJwt)
    {
        _startupJwt = startupJwt is null
            ? null
            : new JwtOptions
            {
                Authority = startupJwt.Authority,
                Audience = startupJwt.Audience,
                RequireHttpsMetadata = startupJwt.RequireHttpsMetadata
            };
    }

    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, GatewayAuthOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = GatewayAuthExtensions.Validate(options)
            .Select(e => $"{GatewayAuthOptions.SectionName}: {e}")
            .ToList();

        if (!JwtEquivalent(_startupJwt, options.Jwt))
        {
            errors.Add(
                $"{GatewayAuthOptions.SectionName}: Jwt settings changed after startup. JWT bearer validation is configured " +
                "once at startup, so restart the gateway to apply Auth:Jwt changes; authentication fails closed until then.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    /// <summary>
    /// True when two JWT configurations are operationally identical. An empty authority means JWT is disabled,
    /// in which case the remaining fields are irrelevant.
    /// </summary>
    internal static bool JwtEquivalent(JwtOptions? startup, JwtOptions? current)
    {
        var startupAuthority = Normalize(startup?.Authority);
        var currentAuthority = Normalize(current?.Authority);

        if (startupAuthority is null && currentAuthority is null)
            return true;

        return string.Equals(startupAuthority, currentAuthority, StringComparison.Ordinal) &&
               string.Equals(Normalize(startup?.Audience), Normalize(current?.Audience), StringComparison.Ordinal) &&
               (startup?.RequireHttpsMetadata ?? true) == (current?.RequireHttpsMetadata ?? true);
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
