namespace ToolGateway.Contracts;

/// <summary>
/// Names of the gateway's <c>IHttpClientFactory</c> clients shared by the host and the plugins.
/// </summary>
public static class GatewayHttpClients
{
    /// <summary>
    /// The client for the gateway's own server-side calls to its API (the dashboard pages and the built-in
    /// self-tests). Its base address is the gateway itself, and its requests to the gateway's own loopback address
    /// and port carry an internal admin credential, so they work when <c>Auth:TrustLoopbackForInternal</c> is
    /// false. The default client and every other named client never carry it.
    /// </summary>
    /// <remarks>
    /// Use it only for the gateway's calls to itself, never to fetch a URL that a caller or a model supplied:
    /// such a URL could point back at the gateway and run with admin rights.
    /// </remarks>
    public const string Self = "ToolGateway.Self";
}
