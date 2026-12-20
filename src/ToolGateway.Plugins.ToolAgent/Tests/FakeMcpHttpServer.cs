using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace ToolGateway.Plugins.ToolAgent.Tests;

/// <summary>
/// A minimal Streamable HTTP MCP server played by message handlers, so tests can drive the SDK's real HTTP transport
/// without a network. Each HttpClient gets its own handler (see <see cref="CreateHandler"/>), and all of them share
/// this server's state. The one tool, <c>forecast(city)</c>, marks <c>city</c> with <c>x-mcp-header</c>, so the SDK
/// mirrors it into an <c>Mcp-Param-City</c> header when it knows the tool's definition.
/// </summary>
internal sealed class FakeMcpHttpServer
{
    private readonly object _gate = new();
    private readonly List<Handler> _handlers = [];
    private readonly List<string?> _paramHeaders = [];
    private int _sessions;

    /// <summary>When set, initialization fails with HTTP 500.</summary>
    public bool FailInitialize { get; set; }

    /// <summary>When set, the next tool call fails as a broken connection would.</summary>
    public bool FailNextCall { get; set; }

    /// <summary>The handlers created so far, one per HttpClient, in order.</summary>
    public IReadOnlyList<Handler> Handlers
    {
        get
        {
            lock (_gate)
                return [.. _handlers];
        }
    }

    /// <summary>The <c>Mcp-Param-City</c> header of each tool call that reached the server, or null where it was missing.</summary>
    public IReadOnlyList<string?> ParamHeaders
    {
        get
        {
            lock (_gate)
                return [.. _paramHeaders];
        }
    }

    public HttpMessageHandler CreateHandler()
    {
        var handler = new Handler(this);
        lock (_gate)
            _handlers.Add(handler);
        return handler;
    }

    private async Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request, CancellationToken ct)
    {
        // No standalone event stream; a DELETE ends a session.
        if (request.Method != HttpMethod.Post)
            return new HttpResponseMessage(request.Method == HttpMethod.Delete ? HttpStatusCode.OK : HttpStatusCode.MethodNotAllowed);

        var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
        if (body["id"] is not { } id)
            return new HttpResponseMessage(HttpStatusCode.Accepted); // a notification

        var response = new HttpResponseMessage(HttpStatusCode.OK);
        JsonNode result;
        switch (body["method"]?.GetValue<string>())
        {
            case "initialize":
                if (FailInitialize)
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError);
                result = new JsonObject
                {
                    ["protocolVersion"] = body["params"]!["protocolVersion"]!.GetValue<string>(),
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = "fake-http", ["version"] = "1.0.0" }
                };
                response.Headers.Add("Mcp-Session-Id", $"session-{Interlocked.Increment(ref _sessions)}");
                break;

            case "tools/list":
                result = JsonNode.Parse("""
                    {"tools":[{"name":"forecast","description":"Weather for a city","inputSchema":
                      {"type":"object","properties":{"city":{"type":"string","x-mcp-header":"City"}},"required":["city"]}}]}
                    """)!;
                break;

            case "tools/call":
                if (FailNextCall)
                {
                    FailNextCall = false;
                    throw new HttpRequestException("The connection was reset.");
                }

                lock (_gate)
                    _paramHeaders.Add(request.Headers.TryGetValues("Mcp-Param-City", out var values) ? string.Join(",", values) : null);
                var city = body["params"]?["arguments"]?["city"]?.GetValue<string>();
                result = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = $"Sunny in {city}" }) };
                break;

            default:
                // As a server from before the method existed (the SDK probes with server/discover first).
                response.Content = Json(new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = id.DeepClone(),
                    ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Method not found" }
                });
                return response;
        }

        response.Content = Json(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result });
        return response;
    }

    private static StringContent Json(JsonNode node) => new(node.ToJsonString(), Encoding.UTF8, "application/json");

    /// <summary>One HttpClient's view of the server; records whether it was disposed.</summary>
    internal sealed class Handler(FakeMcpHttpServer server) : HttpMessageHandler
    {
        public bool Disposed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            server.HandleAsync(request, cancellationToken);

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
