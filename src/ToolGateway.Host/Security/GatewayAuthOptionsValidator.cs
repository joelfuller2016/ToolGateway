using Microsoft.Extensions.Options;

namespace ToolGateway.Host.Security;

/// <summary>
/// Validates <see cref="GatewayAuthOptions"/> whenever the options are bound, including after a
/// configuration reload, using the same rules enforced at startup.
/// </summary>
internal sealed class GatewayAuthOptionsValidator : IValidateOptions<GatewayAuthOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, GatewayAuthOptions options)
    {
        var errors = GatewayAuthExtensions.Validate(options);
        return errors.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(errors.Select(e => $"{GatewayAuthOptions.SectionName}: {e}"));
    }
}
