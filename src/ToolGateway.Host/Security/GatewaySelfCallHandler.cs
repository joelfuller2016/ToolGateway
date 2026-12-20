using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace ToolGateway.Host.Security;

/// <summary>
/// The message handler of the <see cref="ToolGateway.Contracts.GatewayHttpClients.Self"/> client, and of no other
/// client: it adds the <see cref="GatewayInternalCredential"/> to the client's requests addressed to this gateway's own
/// listening address. Dashboard pages and self-tests call the gateway's API over HTTP from the server, and with
/// <c>Auth:TrustLoopbackForInternal</c> false those calls need a credential. Requests to any other host or port are
/// never changed.
/// </summary>
/// <remarks>
/// <para>
/// The self client follows no redirects, so the credential can never travel on to another host. The credential goes
/// in <c>Authorization: Bearer</c> when the request has no <c>Authorization</c>. When the request already carries an
/// <c>Authorization</c> header meant for a proxied backend (an API Tester request with the backend's Basic credential,
/// say), it goes in <c>X-API-Key</c> instead: that header takes precedence for gateway authentication, the backend
/// header is forwarded untouched, and the proxy strips <c>X-API-Key</c>.
/// </para>
/// <para>
/// A request that already carries a gateway credential (<c>X-API-Key</c>, a bearer gateway key, or any bearer token
/// when JWT is enabled) is sent unchanged and judged on that credential.
/// </para>
/// </remarks>
internal sealed class GatewaySelfCallHandler : DelegatingHandler
{
    private const string AuthorizationHeader = "Authorization";

    private readonly GatewayInternalCredential _credential;
    private readonly GatewayCredentialFilter _credentials;
    private readonly IServer _server;

    /// <summary>Creates the handler.</summary>
    public GatewaySelfCallHandler(GatewayInternalCredential credential, GatewayCredentialFilter credentials, IServer server)
    {
        _credential = credential;
        _credentials = credentials;
        _server = server;
    }

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        AddCredentialToSelfCall(request);
        return base.SendAsync(request, cancellationToken);
    }

    /// <inheritdoc />
    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        AddCredentialToSelfCall(request);
        return base.Send(request, cancellationToken);
    }

    private void AddCredentialToSelfCall(HttpRequestMessage request)
    {
        if (request.Headers.NonValidated.Contains(ApiKeyAuthenticationHandler.HeaderName) ||
            !IsSelfTarget(request.RequestUri, ListeningAddresses(_server)))
        {
            return;
        }

        if (!request.Headers.NonValidated.TryGetValues(AuthorizationHeader, out var authorization))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _credential.Key);
        else if (!_credentials.IsGatewayAuthorization(authorization.ToString()))
            request.Headers.TryAddWithoutValidation(ApiKeyAuthenticationHandler.HeaderName, _credential.Key);
    }

    /// <summary>The addresses the server is bound to (empty until it has started).</summary>
    internal static IEnumerable<string> ListeningAddresses(IServer server) =>
        server.Features.Get<IServerAddressesFeature>()?.Addresses ?? (IEnumerable<string>)[];

    /// <summary>
    /// A base address that reaches this gateway over loopback, chosen from the bound addresses in this order: an
    /// explicitly bound loopback listener (HTTP before HTTPS), then an HTTP wildcard listener (<c>0.0.0.0</c> or
    /// <c>[::]</c>) as <c>127.0.0.1</c>, then an HTTPS wildcard listener as <c>localhost</c>, the name development
    /// certificates cover. A certificate issued only for the machine's name fits none of these; for that case add an
    /// HTTP loopback listener or set <see cref="GatewayAuthOptions.SelfCallBaseAddress"/>. Null while no such address is
    /// bound, for example before the server has started.
    /// </summary>
    internal static Uri? LoopbackBaseAddress(IEnumerable<string> listeningAddresses)
    {
        Uri? best = null;
        var bestRank = int.MaxValue;
        foreach (var address in listeningAddresses)
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out var listening) || listening.Port <= 0)
                continue;

            var https = string.Equals(listening.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
            Uri candidate;
            int rank;
            if (LoopbackTrust.IsLoopbackHost(listening.Host))
            {
                candidate = new Uri(listening.GetLeftPart(UriPartial.Authority));
                rank = https ? 1 : 0;
            }
            else if (IPAddress.TryParse(listening.Host.Trim('[', ']'), out var ip) &&
                     (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)))
            {
                candidate = new UriBuilder(listening.Scheme, https ? "localhost" : IPAddress.Loopback.ToString(), listening.Port).Uri;
                rank = https ? 3 : 2;
            }
            else
            {
                continue;
            }

            if (rank < bestRank)
            {
                best = candidate;
                bestRank = rank;
            }
        }

        return best;
    }

    /// <summary>
    /// True when <paramref name="target"/> names a loopback host (<c>localhost</c>, <c>127.0.0.1</c>, <c>[::1]</c>)
    /// on a scheme and port that this gateway listens on through a loopback or wildcard address.
    /// </summary>
    internal static bool IsSelfTarget(Uri? target, IEnumerable<string> listeningAddresses)
    {
        if (target is not { IsAbsoluteUri: true } || !LoopbackTrust.IsLoopbackHost(target.Host))
            return false;

        foreach (var address in listeningAddresses)
        {
            if (Uri.TryCreate(address, UriKind.Absolute, out var listening) &&
                string.Equals(listening.Scheme, target.Scheme, StringComparison.OrdinalIgnoreCase) &&
                listening.Port == target.Port &&
                Reaches(target.Host, listening.Host))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when the loopback <paramref name="targetHost"/> connects to a socket bound to <paramref name="listeningHost"/>
    /// (as Kestrel reports it: wildcard bindings appear as <c>0.0.0.0</c> or <c>[::]</c>). A <c>localhost</c> or
    /// dual-mode <c>[::]</c> binding accepts every loopback address, <c>0.0.0.0</c> accepts IPv4 loopback, and a
    /// specific loopback address accepts itself; each of them accepts the <c>localhost</c> name.
    /// </summary>
    private static bool Reaches(string targetHost, string listeningHost)
    {
        if (string.Equals(listeningHost, "localhost", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!IPAddress.TryParse(listeningHost.Trim('[', ']'), out var listening))
            return false;

        // A null target address is the localhost name.
        var target = IPAddress.TryParse(targetHost.Trim('[', ']'), out var address) ? address : null;
        if (listening.Equals(IPAddress.IPv6Any))
            return true;
        if (listening.Equals(IPAddress.Any))
            return target is null || target.AddressFamily == AddressFamily.InterNetwork;
        return IPAddress.IsLoopback(listening) && (target is null || target.Equals(listening));
    }
}
