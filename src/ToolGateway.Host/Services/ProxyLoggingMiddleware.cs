using System.Diagnostics;
using System.Text;
using ToolGateway.Host.Security;

namespace ToolGateway.Host.Services;

public sealed class ProxyLoggingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ProxyLogService _logService;
    private readonly ProxyApiRegistry _registry;
    private readonly ILogger<ProxyLoggingMiddleware> _logger;
    private readonly int _maxBodySize;

    /// <summary>Replacement text stored in proxy logs for credential-bearing headers.</summary>
    internal const string RedactedValue = "[REDACTED]";

    /// <summary>
    /// Headers whose values are credentials and must never be retained in proxy logs, which are
    /// readable through <c>GET /api/proxy/logs</c>.
    /// </summary>
    internal static readonly HashSet<string> SensitiveHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization",
        "Proxy-Authorization",
        "X-API-Key",
        "X-Auth-Token",
        "Cookie",
        "Set-Cookie"
    };

    private static readonly HashSet<string> LoggableContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/json",
        "text/plain",
        "text/html",
        "text/xml",
        "application/xml",
        "application/x-www-form-urlencoded"
    };

    public ProxyLoggingMiddleware(
        RequestDelegate next,
        ProxyLogService logService,
        ProxyApiRegistry registry,
        ILogger<ProxyLoggingMiddleware> logger,
        IConfiguration configuration)
    {
        _next = next;
        _logService = logService;
        _registry = registry;
        _logger = logger;
        _maxBodySize = configuration.GetValue("Proxy:MaxBodyLogSize", 8192);
    }

    public async Task InvokeAsync(HttpContext context)
    {
        // Only intercept proxy routes
        if (!context.Request.Path.StartsWithSegments("/proxy", out var remaining))
        {
            await _next(context);
            return;
        }

        // Extract API name from path: /proxy/{apiName}/{**rest}
        var pathStr = remaining.Value?.TrimStart('/') ?? string.Empty;
        var slashIndex = pathStr.IndexOf('/');
        var apiName = slashIndex > 0 ? pathStr[..slashIndex] : pathStr;

        if (string.IsNullOrEmpty(apiName))
        {
            await _next(context);
            return;
        }

        // Capture request body
        context.Request.EnableBuffering();
        string? requestBody = null;
        if (context.Request.ContentLength is null or > 0 && IsLoggableContentType(context.Request.ContentType))
        {
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8, leaveOpen: true);
            requestBody = await reader.ReadToEndAsync();
            if (requestBody.Length > _maxBodySize)
                requestBody = requestBody[.._maxBodySize] + "...[truncated]";
            context.Request.Body.Position = 0;
        }

        // Capture request headers (credentials redacted)
        var requestHeaders = CaptureHeaders(context.Request.Headers);

        // Only buffer the response if the request looks like it will produce a
        // text-based response worth logging. For large/streaming responses (SSE,
        // binary downloads) we skip buffering to avoid memory issues and latency.
        // We check Content-Length on the request side as a heuristic; the actual
        // content type is only known after _next runs.
        const int MaxResponseBufferSize = 1_048_576; // 1 MB
        var shouldBufferResponse = true;

        // If client asks for streaming (Accept: text/event-stream), skip buffering
        if (context.Request.Headers.Accept.ToString().Contains("text/event-stream"))
            shouldBufferResponse = false;

        var originalBody = context.Response.Body;
        MemoryStream? responseBodyStream = null;

        if (shouldBufferResponse)
        {
            responseBodyStream = new MemoryStream();
            context.Response.Body = responseBodyStream;
        }

        var sw = Stopwatch.StartNew();
        string? error = null;

        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            throw;
        }
        finally
        {
            sw.Stop();

            string? responseBody = null;

            if (responseBodyStream is not null)
            {
                try
                {
                    // If the response grew too large, skip reading the body text
                    // but still copy it through to the client.
                    responseBodyStream.Seek(0, SeekOrigin.Begin);

                    if (responseBodyStream.Length <= MaxResponseBufferSize &&
                        IsLoggableContentType(context.Response.ContentType))
                    {
                        using var responseReader = new StreamReader(responseBodyStream, Encoding.UTF8, leaveOpen: true);
                        responseBody = await responseReader.ReadToEndAsync();
                        if (responseBody.Length > _maxBodySize)
                            responseBody = responseBody[.._maxBodySize] + "...[truncated]";
                        responseBodyStream.Seek(0, SeekOrigin.Begin);
                    }

                    await responseBodyStream.CopyToAsync(originalBody);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to capture proxy response body for logging");
                }

                context.Response.Body = originalBody;
                responseBodyStream.Dispose();
            }

            // Capture response headers (credentials redacted)
            var responseHeaders = CaptureHeaders(context.Response.Headers);

            // Resolve destination URL
            var api = _registry.GetApi(apiName);
            var restPath = slashIndex > 0 ? pathStr[slashIndex..] : "/";
            var destinationUrl = api is not null ? $"{api.BaseUrl.TrimEnd('/')}{restPath}" : null;

            // Log the entry
            var logEntry = new ProxyLogEntry
            {
                ApiName = apiName,
                Method = context.Request.Method,
                RequestUrl = context.Request.Path + context.Request.QueryString,
                DestinationUrl = destinationUrl,
                RequestHeaders = requestHeaders,
                RequestBody = requestBody,
                StatusCode = context.Response.StatusCode,
                ResponseHeaders = responseHeaders,
                ResponseBody = responseBody,
                DurationMs = sw.ElapsedMilliseconds,
                Error = error
            };

            _logService.Add(logEntry);

            _logger.LogInformation("PROXY {Method} {Path} -> {Status} ({Duration}ms)",
                context.Request.Method, context.Request.Path,
                context.Response.StatusCode, sw.ElapsedMilliseconds);
        }
    }

    /// <summary>
    /// Copies headers for logging, replacing the values of <see cref="SensitiveHeaders"/> and of Tailscale Serve's
    /// <c>Tailscale-User-*</c> identity headers with <see cref="RedactedValue"/> so credentials and tailnet identities are
    /// never retained.
    /// </summary>
    internal static Dictionary<string, string> CaptureHeaders(IHeaderDictionary headers)
    {
        ArgumentNullException.ThrowIfNull(headers);

        var captured = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in headers)
        {
            captured[header.Key] = SensitiveHeaders.Contains(header.Key) || TailnetIdentity.IsUserHeader(header.Key)
                ? RedactedValue
                : header.Value.ToString();
        }

        return captured;
    }

    private static bool IsLoggableContentType(string? contentType)
    {
        if (string.IsNullOrEmpty(contentType)) return false;
        foreach (var loggable in LoggableContentTypes)
        {
            if (contentType.Contains(loggable, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
