using Yarp.ReverseProxy.Forwarder;

namespace ToolGateway.Host.Services;

/// <summary>
/// Custom YARP HttpTransformer that injects default headers from proxy API configuration.
/// Default headers are only added if the client request does not already include them.
/// Path rewriting is handled by the caller before SendAsync.
/// </summary>
public sealed class ProxyHttpTransformer : HttpTransformer
{
    private readonly string _apiName;
    private readonly Dictionary<string, string> _defaultHeaders;

    public ProxyHttpTransformer(string apiName, Dictionary<string, string> defaultHeaders)
    {
        _apiName = apiName;
        _defaultHeaders = defaultHeaders;
    }

    public override async ValueTask TransformRequestAsync(
        HttpContext httpContext,
        HttpRequestMessage proxyRequest,
        string destinationPrefix,
        CancellationToken cancellationToken)
    {
        await base.TransformRequestAsync(httpContext, proxyRequest, destinationPrefix, cancellationToken);

        // Inject default headers that aren't already present
        foreach (var (key, value) in _defaultHeaders)
        {
            if (!proxyRequest.Headers.Contains(key) &&
                !(proxyRequest.Content?.Headers.Contains(key) ?? false))
            {
                proxyRequest.Headers.TryAddWithoutValidation(key, value);
            }
        }
    }
}
