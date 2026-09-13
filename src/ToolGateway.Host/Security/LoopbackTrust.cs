using System.Net;

namespace ToolGateway.Host.Security;

/// <summary>
/// Decides whether a request comes directly from a process on this machine.
/// </summary>
/// <remarks>
/// Reverse proxies and tunnels (Tailscale Serve/Funnel, Cloudflare Tunnel, nginx) also connect
/// from the loopback interface, so a loopback socket alone is not proof of a local caller.
/// All three conditions must hold: loopback remote address, a loopback <c>Host</c> header, and
/// no forwarding or proxy headers. These signals are client-influenced, which is why the exemption
/// is off by default; public surfaces must never rely on this check.
/// </remarks>
public static class LoopbackTrust
{
    private static readonly HashSet<string> ForwardingHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Forwarded",
        "Via",
        "X-Real-IP",
        "X-Client-IP",
        "X-Original-Forwarded-For",
        "CF-Connecting-IP",
        "True-Client-IP",
        "Fastly-Client-IP"
    };

    // Any header in these families indicates a proxy or tunnel hop (X-Forwarded-For/Host/Proto/Port/
    // Server/..., Tailscale-User-Login/Name/Funnel-Request/...).
    private static readonly string[] ForwardingHeaderPrefixes = ["X-Forwarded-", "Tailscale-"];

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

        foreach (var name in context.Request.Headers.Keys)
        {
            if (IsForwardingHeader(name))
                return false;
        }

        return IsLoopbackHost(context.Request.Host.Host);
    }

    /// <summary>True when <paramref name="name"/> is a known forwarding/proxy header or belongs to a forwarding family.</summary>
    internal static bool IsForwardingHeader(string name)
    {
        if (ForwardingHeaders.Contains(name))
            return true;

        foreach (var prefix in ForwardingHeaderPrefixes)
        {
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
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
