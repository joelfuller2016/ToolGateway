using ToolGateway.Host.Security;
using Yarp.ReverseProxy.Forwarder;

namespace ToolGateway.Host.Services;

/// <summary>
/// Custom YARP HttpTransformer that removes the gateway's own credential from the outgoing request and then
/// injects default headers from proxy API configuration.
/// Default headers are only added if the client request does not already include them.
/// Path rewriting is handled by the caller before SendAsync.
/// </summary>
public sealed class ProxyHttpTransformer : HttpTransformer
{
    private readonly string _apiName;
    private readonly Dictionary<string, string> _defaultHeaders;
    private readonly GatewayCredentialFilter _credentialFilter;

    public ProxyHttpTransformer(string apiName, Dictionary<string, string> defaultHeaders, GatewayCredentialFilter credentialFilter)
    {
        ArgumentNullException.ThrowIfNull(credentialFilter);
        _apiName = apiName;
        _defaultHeaders = defaultHeaders;
        _credentialFilter = credentialFilter;
    }

    public override async ValueTask TransformRequestAsync(
        HttpContext httpContext,
        HttpRequestMessage proxyRequest,
        string destinationPrefix,
        CancellationToken cancellationToken)
    {
        await base.TransformRequestAsync(httpContext, proxyRequest, destinationPrefix, cancellationToken);

        // The credential used to authenticate with the gateway never goes upstream, and removing it first lets
        // the backend's own configured credential below take its place.
        _credentialFilter.RemoveGatewayCredentials(httpContext.Request, proxyRequest);

        // Inject default headers that aren't already present. A request header (Authorization, X-API-Key, ...) goes
        // on the request and a content header (Content-Type, ...) on the body, if there is one. The non-validated
        // lookups and TryAdd never throw for a name that belongs to the other collection, which Contains does.
        foreach (var (key, value) in _defaultHeaders)
        {
            if (proxyRequest.Headers.NonValidated.Contains(key) ||
                (proxyRequest.Content?.Headers.NonValidated.Contains(key) ?? false))
            {
                continue;
            }

            if (!proxyRequest.Headers.TryAddWithoutValidation(key, value))
                proxyRequest.Content?.Headers.TryAddWithoutValidation(key, value);
        }
    }
}
