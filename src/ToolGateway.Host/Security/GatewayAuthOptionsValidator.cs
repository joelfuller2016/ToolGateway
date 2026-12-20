using Microsoft.Extensions.Options;

namespace ToolGateway.Host.Security;

/// <summary>
/// Validates <see cref="GatewayAuthOptions"/> whenever the options are bound, including after a
/// configuration reload, using the same rules enforced at startup.
/// </summary>
/// <remarks>
/// <c>Auth:Enabled</c> (which decides the authorization policies) and <c>Auth:Jwt</c> (issuer discovery,
/// audience, scheme selection) are applied once at startup and cannot be rebuilt at runtime. A reload that
/// changes either one therefore fails validation. While a rejected configuration is in place,
/// <see cref="AuthConfigurationGuardHandler"/> denies every protected request, so the gateway fails closed
/// until it is restarted or the previous values are restored.
/// </remarks>
internal sealed class GatewayAuthOptionsValidator : IValidateOptions<GatewayAuthOptions>
{
    private readonly bool _startupEnabled;
    private readonly JwtOptions? _startupJwt;
    private readonly IConfiguration? _section;

    /// <summary>Creates the validator with the settings the host started with.</summary>
    /// <param name="startupEnabled"><c>Auth:Enabled</c> at startup.</param>
    /// <param name="startupJwt"><c>Auth:Jwt</c> at startup.</param>
    /// <param name="section">
    /// The live <c>Auth</c> section the options are bound from, so API key entries the binder could not read are
    /// rejected on reload as they are at startup.
    /// </param>
    public GatewayAuthOptionsValidator(bool startupEnabled, JwtOptions? startupJwt, IConfiguration? section = null)
    {
        _startupEnabled = startupEnabled;
        _startupJwt = startupJwt is null
            ? null
            : new JwtOptions
            {
                Authority = startupJwt.Authority,
                Audience = startupJwt.Audience,
                RequireHttpsMetadata = startupJwt.RequireHttpsMetadata
            };
        _section = section;
    }

    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, GatewayAuthOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = GatewayAuthExtensions.Validate(options, _section)
            .Select(e => $"{GatewayAuthOptions.SectionName}: {e}")
            .ToList();

        if (options.Enabled != _startupEnabled)
        {
            errors.Add(
                $"{GatewayAuthOptions.SectionName}: Enabled changed after startup (was {_startupEnabled}, now {options.Enabled}). " +
                "Authorization policies are built once at startup, so restart the gateway to apply this change; " +
                "protected requests are denied until then.");
        }

        if (!JwtEquivalent(_startupJwt, options.Jwt))
        {
            errors.Add(
                $"{GatewayAuthOptions.SectionName}: Jwt settings changed after startup. JWT bearer validation is configured " +
                "once at startup, so restart the gateway to apply Auth:Jwt changes; protected requests are denied until then.");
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
