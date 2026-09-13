using System.Net;

namespace ToolGateway.Host.Security;

/// <summary>
/// Decides whether a request comes directly from a process on this machine.
/// </summary>
/// <remarks>
/// Reverse proxies and tunnels (Tailscale Serve/Funnel, Cloudflare Tunnel, nginx) also connect
/// from the loopback interface, so a loopback socket alone is not proof of a local caller.
/// All three conditions must hold: loopback remote address, a loopback <c>Host</c> header, and
/// no forwarding headers. Public surfaces must never rely on this check.
/// </remarks>
public static class LoopbackTrust
{
    private static readonly string[] ForwardingHeaders =
    [
        "X-Forwarded-For",
        "X-Forwarded-Host",
        "X-Forwarded-Proto",
        "X-Real-IP",
        "Forwarded",
        "CF-Connecting-IP",
        "True-Client-IP",
        "Tailscale-User-Login",
        "Tailscale-Funnel-Request"
    ];

    /// <summary>True when the request is a direct, unproxied call from this machine.</summary>
    public static bool IsTrustedLoopback(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var remote = context.Connection.RemoteIpAddress;
        if (remote is null)
            return false;
        if (remote.IsIPv4MappedToIPv6)
            remote = remote.MapToIPv4();
        if (!IPAddress.IsLoopback(remote))
            return false;

        foreach (var header in ForwardingHeaders)
        {
            if (context.Request.Headers.ContainsKey(header))
                return false;
        }

        return IsLoopbackHost(context.Request.Host.Host);
    }

    /// <summary>True for <c>localhost</c> and loopback IP literals (IPv4 or bracketed IPv6).</summary>
    internal static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return false;
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
            return true;

        var literal = host.Trim('[', ']');
        return IPAddress.TryParse(literal, out var ip) && IPAddress.IsLoopback(ip);
    }
}
