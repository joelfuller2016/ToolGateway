using System.Text.Json;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace ToolGateway.Plugins.ToolAgent.Tools;

/// <summary>
/// Tool source backed by an MCP server over stdio or HTTP.
/// </summary>
/// <remarks>
/// The client connects lazily. Every operation holds a lease on the client it uses, so a client that is
/// retired (after a transport failure) or released at shutdown is disposed only when its last in-flight
/// operation completes — concurrent callers never see a client disposed underneath them. Protocol-level
/// errors (<c>McpException</c>) keep the session; only transport failures force a reconnect. A session the
/// server ended while nothing used it (for example its process exited while idle) is retired when the next
/// operation needs it, and that operation reconnects instead of failing on the dead session.
/// <para>
/// A lease also owns the transport its client was created with (for HTTP, the transport and its HttpClient), which
/// the client does not dispose: it is disposed after the client, and also when initialization fails. The HttpClient
/// has no timeout of its own, so the registry's deadline governs and a long call is not cut off at HttpClient's
/// 100-second default. A replacement client is given the tool definitions of the latest listing, so the SDK keeps
/// sending the <c>Mcp-Param-*</c> headers that <c>x-mcp-header</c> schema annotations ask for.
/// </para>
/// </remarks>
public sealed class McpToolSource : IToolSource
{
    private readonly McpServerConfig _config;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger _logger;
    private readonly Func<CancellationToken, Task<McpConnection>> _connect;
    private readonly Func<HttpMessageHandler>? _httpHandler;
    private readonly object _gate = new();

    // Serializes connection attempts. Intentionally never disposed: callers may still be waiting on it when the
    // source is disposed, and SemaphoreSlim only needs disposal when its AvailableWaitHandle has been used.
    private readonly SemaphoreSlim _connectLock = new(1, 1);

    private ClientLease? _current; // guarded by _gate
    private bool _disposed;        // guarded by _gate
    private IReadOnlyList<Tool>? _knownTools; // definitions from the latest listing, given to a replacement client

    /// <summary>Creates a source for <paramref name="config"/>.</summary>
    public McpToolSource(McpServerConfig config, ILoggerFactory loggerFactory)
        : this(config, loggerFactory, connect: null)
    {
    }

    /// <summary>
    /// Creates a source that opens sessions with <paramref name="connect"/>, or over the configured transport when it
    /// is null, sending HTTP requests through <paramref name="httpHandler"/> when one is given. Tests pass a connection
    /// to an in-process server so they can end a session on purpose, or a handler that plays an HTTP server.
    /// </summary>
    internal McpToolSource(
        McpServerConfig config,
        ILoggerFactory loggerFactory,
        Func<CancellationToken, Task<McpConnection>>? connect,
        Func<HttpMessageHandler>? httpHandler = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _config = config;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<McpToolSource>();
        _httpHandler = httpHandler;
        _connect = connect ?? ConnectAsync;
    }

    /// <inheritdoc />
    public string Name => _config.Name;

    /// <inheritdoc />
    public async Task<IReadOnlyList<SourceTool>> ListToolsAsync(CancellationToken ct)
    {
        var lease = await AcquireAsync(ct).ConfigureAwait(false);
        try
        {
            var tools = await lease.Client.ListToolsAsync(cancellationToken: ct).ConfigureAwait(false);
            Volatile.Write(ref _knownTools, [.. tools.Select(t => t.ProtocolTool)]);
            var names = FilterToolNames(tools.Select(t => t.Name), _config.IncludeTools, _config.ExcludeTools);
            return tools
                .Where(t => names.Contains(t.Name))
                .Select(t => new SourceTool(t.Name, t.Description, t.ProtocolTool.InputSchema))
                .ToList();
        }
        catch (Exception ex) when (IsTransportFailure(ex, lease.Client.Completion.IsCompleted, ct))
        {
            Retire(lease, ex);
            throw;
        }
        finally
        {
            await ReleaseAsync(lease).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<SourceToolResult> CallToolAsync(
        string toolName,
        IReadOnlyDictionary<string, JsonElement> arguments,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        ArgumentNullException.ThrowIfNull(arguments);

        var lease = await AcquireAsync(ct).ConfigureAwait(false);
        try
        {
            var args = arguments.ToDictionary(kv => kv.Key, kv => (object?)kv.Value, StringComparer.Ordinal);
            var result = await lease.Client.CallToolAsync(toolName, args, cancellationToken: ct).ConfigureAwait(false);
            var (text, hasText) = Render(result);
            return new SourceToolResult(result.IsError == true, text) { HasTextContent = hasText };
        }
        catch (Exception ex) when (IsTransportFailure(ex, lease.Client.Completion.IsCompleted, ct))
        {
            Retire(lease, ex);
            throw;
        }
        finally
        {
            await ReleaseAsync(lease).ConfigureAwait(false);
        }
    }

    /// <summary>Applies include/exclude lists to tool names (case-sensitive, as MCP names are).</summary>
    internal static HashSet<string> FilterToolNames(
        IEnumerable<string> names,
        IReadOnlyCollection<string> include,
        IReadOnlyCollection<string> exclude)
    {
        var result = new HashSet<string>(names, StringComparer.Ordinal);
        if (include.Count > 0)
            result.IntersectWith(include);
        if (exclude.Count > 0)
            result.ExceptWith(exclude);
        return result;
    }

    /// <summary>
    /// Flattens MCP content blocks into text; non-text blocks are summarized, not inlined. When no block carries text,
    /// the structured result (JSON) is added, so an image plus structured data still returns the data.
    /// </summary>
    internal static string RenderContent(CallToolResult result) => Render(result).Text;

    /// <summary>
    /// Renders <paramref name="result"/> as <see cref="RenderContent"/> does and reports whether any of the text came
    /// from the tool (a text block or the structured result), rather than only from placeholders for omitted blocks.
    /// </summary>
    private static (string Text, bool HasText) Render(CallToolResult result)
    {
        var parts = new List<string>();
        var hasText = false;
        foreach (var block in result.Content)
        {
            if (block is TextContentBlock text)
            {
                parts.Add(text.Text);
                hasText |= !string.IsNullOrWhiteSpace(text.Text);
            }
            else
            {
                parts.Add($"[{block.Type} content omitted]");
            }
        }

        // Servers that return structured content normally repeat it as text, so it is added only when no text came.
        if (!hasText && result.StructuredContent is { } structured)
        {
            var json = structured.ToString();
            parts.Add(json);
            hasText = !string.IsNullOrWhiteSpace(json);
        }

        return (string.Join("\n", parts), hasText);
    }

    /// <summary>
    /// True for failures of the underlying transport (process exited, pipe or socket closed, HTTP failure),
    /// which require a new connection. MCP protocol and server errors leave the session usable.
    /// </summary>
    /// <remarks>
    /// The SDK cancels requests that are pending, or sent, once the server has ended the session, so a cancellation
    /// that <paramref name="ct"/> did not request (neither the caller nor the registry deadline) on an ended session
    /// is a transport failure too.
    /// </remarks>
    /// <param name="ex">The exception thrown by the operation.</param>
    /// <param name="sessionEnded">Whether the client's session had completed when the operation failed.</param>
    /// <param name="ct">The token the operation ran with.</param>
    internal static bool IsTransportFailure(Exception ex, bool sessionEnded, CancellationToken ct) =>
        ex is IOException or ObjectDisposedException or InvalidOperationException or HttpRequestException ||
        (ex is OperationCanceledException && sessionEnded && !ct.IsCancellationRequested);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        ClientLease? toDispose = null;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;

            if (_current is { } current)
                toDispose = RetireLocked(current);
        }

        // Operations still in flight keep their lease; the last one to finish disposes the client.
        if (toDispose is not null)
            await DisposeConnectionAsync(toDispose).ConfigureAwait(false);
    }

    private async Task<ClientLease> AcquireAsync(CancellationToken ct)
    {
        if (await TryLeaseCurrentAsync().ConfigureAwait(false) is { } lease)
            return lease;

        await _connectLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (await TryLeaseCurrentAsync().ConfigureAwait(false) is { } leased)
                return leased;

            _logger.LogInformation("Connecting to MCP server {Server} over {Transport}", _config.Name, _config.Transport);
            var connection = await _connect(ct).ConfigureAwait(false);
            RestoreKnownTools(connection.Client);

            var created = new ClientLease(connection.Client, connection.Owned);
            bool disposedMeanwhile;
            lock (_gate)
            {
                disposedMeanwhile = _disposed;
                if (!disposedMeanwhile)
                {
                    created.Active = 1;
                    _current = created;
                }
            }

            if (disposedMeanwhile)
            {
                await DisposeConnectionAsync(created).ConfigureAwait(false);
                throw new ObjectDisposedException(nameof(McpToolSource));
            }

            return created;
        }
        finally
        {
            _connectLock.Release();
        }
    }

    /// <summary>Leases the current session, or returns null when there is none to use and a connection is needed.</summary>
    private async ValueTask<ClientLease?> TryLeaseCurrentAsync()
    {
        ClientLease ended;
        ClientLease? toDispose;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_current is not { Retired: false } current)
                return null;

            if (!current.Client.Completion.IsCompleted)
            {
                current.Active++;
                return current;
            }

            // The server ended the session while no operation was using it, so no failure retired it. Retire it now,
            // through the same lease accounting, and let this operation reconnect before it dispatches anything.
            ended = current;
            toDispose = RetireLocked(current);
        }

        var completion = ended.Client.Completion;
        _logger.LogWarning(completion.IsCompletedSuccessfully ? completion.Result.Exception : null,
            "MCP server {Server} ended its session; reconnecting", _config.Name);
        if (toDispose is not null)
            await DisposeConnectionAsync(toDispose).ConfigureAwait(false);
        return null;
    }

    private void Retire(ClientLease lease, Exception reason)
    {
        lock (_gate)
        {
            if (lease.Retired)
                return;

            // The failed operation still holds its lease, so its ReleaseAsync disposes the client.
            _ = RetireLocked(lease);
        }

        _logger.LogWarning(reason, "MCP server {Server} connection failed; it will reconnect on next use", _config.Name);
    }

    /// <summary>
    /// Marks <paramref name="lease"/> retired and no longer current. Returns it when no operation holds it, so the
    /// caller disposes its connection (outside the gate); otherwise the last <see cref="ReleaseAsync"/> does.
    /// </summary>
    /// <remarks>The caller holds <c>_gate</c>.</remarks>
    private ClientLease? RetireLocked(ClientLease lease)
    {
        lease.Retired = true;
        if (ReferenceEquals(_current, lease))
            _current = null;

        if (lease.Active != 0 || lease.Disposed)
            return null;

        lease.Disposed = true;
        return lease;
    }

    private async ValueTask ReleaseAsync(ClientLease lease)
    {
        var dispose = false;
        lock (_gate)
        {
            lease.Active--;
            if (lease.Retired && lease.Active == 0 && !lease.Disposed)
            {
                lease.Disposed = true;
                dispose = true;
            }
        }

        if (dispose)
            await DisposeConnectionAsync(lease).ConfigureAwait(false);
    }

    // The client first, then what its transport owns (the client does not dispose an HttpClientTransport).
    private async ValueTask DisposeConnectionAsync(ClientLease lease)
    {
        try
        {
            await lease.Client.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error disposing MCP client for {Server}", _config.Name);
        }

        await DisposeOwnedAsync(lease.Owned).ConfigureAwait(false);
    }

    private async ValueTask DisposeOwnedAsync(IAsyncDisposable? owned)
    {
        if (owned is null)
            return;

        try
        {
            await owned.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error disposing MCP transport for {Server}", _config.Name);
        }
    }

    // A replacement client starts with an empty tool cache, and the SDK sends Mcp-Param-* headers only for tools in it.
    private void RestoreKnownTools(McpClient client)
    {
        if (Volatile.Read(ref _knownTools) is not { Count: > 0 } known)
            return;

        try
        {
            client.AddKnownTools(known);
        }
        catch (Exception)
        {
            // The SDK rejects the whole batch when one definition has invalid annotations; keep the valid ones.
            foreach (var tool in known)
            {
                try
                {
                    client.AddKnownTools([tool]);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "MCP server {Server}: tool {Tool} was not restored on the new session", _config.Name, tool.Name);
                }
            }
        }
    }

    private async Task<McpConnection> ConnectAsync(CancellationToken ct)
    {
        var (transport, owned) = CreateTransport();
        try
        {
            var client = await McpClient.CreateAsync(transport, loggerFactory: _loggerFactory, cancellationToken: ct).ConfigureAwait(false);
            return new McpConnection(client, owned);
        }
        catch
        {
            // A failed initialization still leaves the transport (and its HttpClient) to release.
            await DisposeOwnedAsync(owned).ConfigureAwait(false);
            throw;
        }
    }

    private (IClientTransport Transport, IAsyncDisposable? Owned) CreateTransport()
    {
        switch (_config.Transport)
        {
            case McpTransportKind.Stdio:
                var stdio = new StdioClientTransport(new StdioClientTransportOptions
                {
                    Name = _config.Name,
                    Command = _config.Command!,
                    Arguments = [.. _config.Arguments],
                    WorkingDirectory = _config.WorkingDirectory,
                    EnvironmentVariables = _config.Environment.ToDictionary(kv => kv.Key, kv => (string?)kv.Value)
                }, _loggerFactory);
                return (stdio, null); // owns nothing outside its session, which (with the process) belongs to the client

            case McpTransportKind.Http:
                var http = CreateHttpClient(_httpHandler?.Invoke());
                try
                {
                    var transport = new HttpClientTransport(new HttpClientTransportOptions
                    {
                        Name = _config.Name,
                        Endpoint = new Uri(_config.Url!),
                        TransportMode = HttpTransportMode.AutoDetect,
                        AdditionalHeaders = new Dictionary<string, string>(_config.Headers)
                    }, http, _loggerFactory, ownsHttpClient: true);
                    return (transport, transport);
                }
                catch
                {
                    http.Dispose();
                    throw;
                }

            default:
                throw new InvalidOperationException($"Unsupported MCP transport '{_config.Transport}'.");
        }
    }

    /// <summary>
    /// An HttpClient with no timeout of its own, so the registry's deadline governs: the default 100 seconds would cut
    /// off calls that <see cref="ToolAgentConfig.ToolCallTimeoutSeconds"/> (up to 600) allows.
    /// </summary>
    internal static HttpClient CreateHttpClient(HttpMessageHandler? handler) =>
        new(handler ?? new SocketsHttpHandler(), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>
    /// A connected client and what must be disposed after it: its transport, when the client does not own it.
    /// </summary>
    internal sealed record McpConnection(McpClient Client, IAsyncDisposable? Owned);

    /// <summary>A connected client plus the operations currently using it. Fields are guarded by the source's gate.</summary>
    private sealed class ClientLease(McpClient client, IAsyncDisposable? owned)
    {
        public McpClient Client { get; } = client;
        public IAsyncDisposable? Owned { get; } = owned;
        public int Active;
        public bool Retired;
        public bool Disposed;
    }
}
