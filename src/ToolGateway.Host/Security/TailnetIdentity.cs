using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace ToolGateway.Host.Security;

/// <summary>
/// Signs in a tailnet user from the identity that Tailscale Serve adds, so a browser on the tailnet can use the
/// dashboard and API through the gateway's Serve address (<see cref="TailnetOptions"/>). Serve connects from loopback,
/// keeps the browser's <c>Host</c>, and replaces any identity header the client sent. Other front doors to the same
/// port, such as cloudflared, also connect from loopback and pass client headers on, so the header alone proves nothing.
/// </summary>
internal static class TailnetIdentity
{
    /// <summary>Login name of the signed-in tailnet user, added by Tailscale Serve.</summary>
    public const string LoginHeader = "Tailscale-User-Login";

    // Tailscale Serve's identity headers: Tailscale-User-Login, -Name, -Profile-Pic.
    private const string UserHeaderPrefix = "Tailscale-User-";

    /// <summary>
    /// Authentication method of a tailnet principal: its identity's authentication type and its
    /// <see cref="ClaimTypes.AuthenticationMethod"/> claim.
    /// </summary>
    public const string AuthenticationMethod = "tailnet";

    // Cloudflare adds the first two to every request through its edge, and the third behind Cloudflare Access; a
    // client cannot remove them.
    private static readonly string[] CloudflareHeaders = ["Cf-Connecting-IP", "Cf-Ray", "Cf-Access-Jwt-Assertion"];

    /// <summary>
    /// The allowed tailnet login of the request, or null when the request is not a tailnet user's. All of these must
    /// hold: tailnet sign-in is on; the peer is loopback; <c>Host</c> is one of <see cref="TailnetOptions.Hosts"/>; no
    /// Cloudflare header is present; the request carries no gateway credential; a POST, PUT, PATCH or DELETE does not
    /// come from another site, and a GET or HEAD from another site is a top-level navigation; and it carries exactly one
    /// <c>Tailscale-User-Login</c>, one of <see cref="TailnetOptions.AllowedLogins"/>.
    /// </summary>
    public static string? TrustedLogin(HttpContext context, TailnetOptions? options, GatewayCredentialFilter credentials)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(credentials);

        if (options is null || options.AllowedLogins.Count == 0)
            return null;

        // Tailscale Serve connects from loopback; a peer anywhere else reached the port some other way.
        var remote = context.Connection.RemoteIpAddress;
        if (remote is { IsIPv4MappedToIPv6: true })
            remote = remote.MapToIPv4();
        if (remote is null || !IPAddress.IsLoopback(remote))
            return null;

        // Serve keeps the Host the browser sent to the Serve address; another loopback front door sends its own name.
        var request = context.Request;
        var host = request.Headers.Host.ToString();
        if (host.Length == 0 || !options.Hosts.Any(h => Same(h, host)))
            return null;

        // cloudflared connects from loopback too, and Cloudflare forwards headers a client sends.
        if (CloudflareHeaders.Any(request.Headers.ContainsKey))
            return null;

        // A caller that presents a gateway credential is judged on that credential alone.
        if (credentials.PresentsGatewayCredential(request))
            return null;

        // Serve adds the identity to every request from the user's device, including those a page elsewhere makes in
        // the same browser, so a request that would change something must come from the gateway's own pages, and a GET
        // or HEAD from another site must be the user opening a page, not an image, script, frame or fetch.
        if (IsChange(request.Method) && FromElsewhere(request, options.Hosts))
            return null;
        if ((HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) && FromAnotherSite(request) &&
            !IsTopLevelNavigation(request))
            return null;

        // Serve sets one value, and none for tagged devices or Funnel requests.
        var logins = request.Headers[LoginHeader];
        if (logins.Count != 1 || logins[0]?.Trim() is not { Length: > 0 } login)
            return null;

        return options.AllowedLogins.Any(a => Same(a, login)) ? login : null;
    }

    /// <summary>The login of a tailnet principal (<see cref="Ticket"/>), or null for any other principal.</summary>
    public static string? LoginOf(ClaimsPrincipal? user) =>
        user?.Identities.FirstOrDefault(i => i.IsAuthenticated && i.AuthenticationType == AuthenticationMethod)?.Name;

    /// <summary>
    /// True while the current settings list <paramref name="login"/> in <see cref="TailnetOptions.AllowedLogins"/>; false
    /// when tailnet sign-in is off or the <c>Auth</c> configuration cannot be read.
    /// </summary>
    public static bool IsAllowed(string login, IOptionsMonitor<GatewayAuthOptions> monitor) =>
        AuthConfigurationGuardHandler.TryGetCurrent(monitor, out var options, out _) &&
        options.Tailnet?.AllowedLogins.Any(a => Same(a, login)) == true;

    /// <summary>
    /// True for a Tailscale Serve identity header (<c>Tailscale-User-Login</c>, <c>-Name</c>, <c>-Profile-Pic</c> or any
    /// other <c>Tailscale-User-*</c>), which the proxy never forwards and its logs never keep.
    /// </summary>
    public static bool IsUserHeader(string name) => name.StartsWith(UserHeaderPrefix, StringComparison.OrdinalIgnoreCase);

    // Configured values are matched without surrounding whitespace, ignoring case.
    private static bool Same(string? configured, string value) =>
        string.Equals(configured?.Trim(), value, StringComparison.OrdinalIgnoreCase);

    // POST, PUT, PATCH and DELETE change something; GET, HEAD and OPTIONS do not.
    private static bool IsChange(string method) =>
        HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method);

    // Browsers mark a request from another site in Sec-Fetch-Site (same-site: another address under the same domain,
    // such as another app on the tailnet), and name the page that sent it in Origin: "null" for a sandboxed page or a
    // redirect from elsewhere, otherwise a scheme, host and port that must be one of the gateway's Serve addresses.
    // Scripts and tools send neither header.
    private static bool FromElsewhere(HttpRequest request, List<string> hosts)
    {
        if (FromAnotherSite(request))
            return true;

        var origin = request.Headers.Origin;
        return origin.Count > 0 && !hosts.Any(h => Same($"https://{h?.Trim()}", origin.ToString()));
    }

    private static bool FromAnotherSite(HttpRequest request) =>
        request.Headers["Sec-Fetch-Site"].ToString() is "cross-site" or "same-site";

    // The browser loading a page in its window or tab, such as after a link the user clicked; a frame is "iframe".
    private static bool IsTopLevelNavigation(HttpRequest request) =>
        request.Headers["Sec-Fetch-Mode"].ToString() == "navigate" && request.Headers["Sec-Fetch-Dest"].ToString() == "document";

    /// <summary>The <see cref="GatewayScopes.Admin"/> principal of a tailnet user, named by <paramref name="login"/>.</summary>
    public static AuthenticationTicket Ticket(string login, string scheme)
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, login),
            new Claim(ClaimTypes.NameIdentifier, $"tailnet:{login}"),
            new Claim(ClaimTypes.AuthenticationMethod, AuthenticationMethod),
            new Claim(GatewayScopes.ScopeClaimType, GatewayScopes.Admin)
        ], AuthenticationMethod);
        return new AuthenticationTicket(new ClaimsPrincipal(identity), scheme);
    }
}
