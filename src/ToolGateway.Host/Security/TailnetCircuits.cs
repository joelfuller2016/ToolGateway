using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.Extensions.Options;

namespace ToolGateway.Host.Security;

/// <summary>
/// The authentication state of a dashboard circuit (Blazor Server), which keeps the user of the connection that opened
/// it. Once <c>Auth:Tailnet</c> no longer lists a tailnet user's login, or tailnet sign-in is turned off, the state drops
/// to anonymous when the settings change, and <see cref="TailnetCircuitHandler"/> ends the circuit at its next activity.
/// </summary>
internal sealed class TailnetAuthenticationStateProvider : ServerAuthenticationStateProvider, IDisposable
{
    private readonly IOptionsMonitor<GatewayAuthOptions> _options;
    private readonly IDisposable? _subscription;
    private string? _login;
    private bool _revoked;

    /// <summary>Creates the provider for one circuit (or one server-rendered request).</summary>
    public TailnetAuthenticationStateProvider(IOptionsMonitor<GatewayAuthOptions> options)
    {
        _options = options;
        _subscription = options.OnChange((_, _) =>
        {
            if (Revoked())
                SetAuthenticationState(Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity()))));
        });
    }

    /// <summary>
    /// True once the circuit's user is a tailnet user whose login the settings no longer allow, or the settings cannot be
    /// read. It stays true, and the login is remembered, so the dropped state cannot reopen the circuit.
    /// </summary>
    public bool Revoked()
    {
        if (!_revoked)
        {
            if (CurrentLogin() is { } login)
                _login = login;
            _revoked = _login is not null && !TailnetIdentity.IsAllowed(_login, _options);
        }

        return _revoked;
    }

    /// <inheritdoc />
    public void Dispose() => _subscription?.Dispose();

    private string? CurrentLogin()
    {
        try
        {
            var state = GetAuthenticationStateAsync();
            return state.IsCompletedSuccessfully ? TailnetIdentity.LoginOf(state.Result.User) : null;
        }
        catch (InvalidOperationException)
        {
            return null; // The host has not set the circuit's user yet.
        }
    }
}

/// <summary>
/// Refuses every inbound activity of a dashboard circuit (an event, an interop call, a navigation or a render
/// acknowledgement) once its tailnet user no longer qualifies (<see cref="TailnetAuthenticationStateProvider.Revoked"/>).
/// The refused activity fails, which ends the circuit, so a page that calls services directly loses access at the next
/// interaction too.
/// </summary>
internal sealed class TailnetCircuitHandler(AuthenticationStateProvider authenticationState) : CircuitHandler
{
    /// <inheritdoc />
    public override Func<CircuitInboundActivityContext, Task> CreateInboundActivityHandler(Func<CircuitInboundActivityContext, Task> next) =>
        context => authenticationState is TailnetAuthenticationStateProvider tailnet && tailnet.Revoked()
            ? Task.FromException(new InvalidOperationException(
                "The tailnet sign-in of this dashboard connection is no longer allowed by Auth:Tailnet; reload the page."))
            : next(context);
}
