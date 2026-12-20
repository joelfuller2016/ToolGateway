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
/// errors (<c>McpException</c>) keep the session; only transport failures force a reconnect.
/// </remarks>
public sealed class McpToolSource : IToolSource
{
    private readonly McpServerConfig _config;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger _logger;
    private readonly object _gate = new();

    // Serializes connection attempts. Intentionally never disposed: callers may still be waiting on it when the
    // source is disposed, and SemaphoreSlim only needs disposal when its AvailableWaitHandle has been used.
    private readonly SemaphoreSlim _connectLock = new(1, 1);

    private ClientLease? _current; // guarded by _gate
    private bool _disposed;        // guarded by _gate

    /// <summary>Creates a source for <paramref name="config"/>.</summary>
    public McpToolSource(McpServerConfig config, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _config = config;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<McpToolSource>();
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
            var names = FilterToolNames(tools.Select(t => t.Name), _config.IncludeTools, _config.ExcludeTools);
            return tools
                .Where(t => names.Contains(t.Name))
                .Select(t => new SourceTool(t.Name, t.Description, t.ProtocolTool.InputSchema))
                .ToList();
        }
        catch (Exception ex) when (IsTransportFailure(ex))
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
        catch (Exception ex) when (IsTransportFailure(ex))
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

    /// <summary>Flattens MCP content blocks into text; non-text blocks are summarized, not inlined.</summary>
    internal static string RenderContent(CallToolResult result) => Render(result).Text;

    /// <summary>
    /// Renders <paramref name="result"/> as <see cref="RenderContent"/> does and reports whether any of the text came
    /// from the tool, rather than only from placeholders for omitted non-text blocks.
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

        if (parts.Count == 0 && result.StructuredContent is { } structured)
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
    internal static bool IsTransportFailure(Exception ex) =>
        ex is IOException or ObjectDisposedException or InvalidOperationException or HttpRequestException;

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        McpClient? toDispose = null;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;

            if (_current is { } current)
            {
                current.Retired = true;
                _current = null;
                if (current.Active == 0 && !current.Disposed)
                {
                    current.Disposed = true;
                    toDispose = current.Client;
                }
            }
        }

        // Operations still in flight keep their lease; the last one to finish disposes the client.
        if (toDispose is not null)
            await DisposeClientAsync(toDispose).ConfigureAwait(false);
    }

    private async Task<ClientLease> AcquireAsync(CancellationToken ct)
    {
        if (TryLeaseCurrent(out var lease))
            return lease;

        await _connectLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (TryLeaseCurrent(out lease))
                return lease;

            _logger.LogInformation("Connecting to MCP server {Server} over {Transport}", _config.Name, _config.Transport);
            var client = await McpClient.CreateAsync(CreateTransport(), loggerFactory: _loggerFactory, cancellationToken: ct)
                .ConfigureAwait(false);

            var created = new ClientLease(client);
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
                await DisposeClientAsync(client).ConfigureAwait(false);
                throw new ObjectDisposedException(nameof(McpToolSource));
            }

            return created;
        }
        finally
        {
            _connectLock.Release();
        }
    }

    private bool TryLeaseCurrent(out ClientLease lease)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_current is { Retired: false } current)
            {
                current.Active++;
                lease = current;
                return true;
            }
        }

        lease = null!;
        return false;
    }

    private void Retire(ClientLease lease, Exception reason)
    {
        lock (_gate)
        {
            if (lease.Retired)
                return;
            lease.Retired = true;
            if (ReferenceEquals(_current, lease))
                _current = null;
        }

        _logger.LogWarning(reason, "MCP server {Server} connection failed; it will reconnect on next use", _config.Name);
    }

    private async ValueTask ReleaseAsync(ClientLease lease)
    {
        McpClient? toDispose = null;
        lock (_gate)
        {
            lease.Active--;
            if (lease.Retired && lease.Active == 0 && !lease.Disposed)
            {
                lease.Disposed = true;
                toDispose = lease.Client;
            }
        }

        if (toDispose is not null)
            await DisposeClientAsync(toDispose).ConfigureAwait(false);
    }

    private async ValueTask DisposeClientAsync(McpClient client)
    {
        try
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error disposing MCP client for {Server}", _config.Name);
        }
    }

    private IClientTransport CreateTransport() => _config.Transport switch
    {
        McpTransportKind.Stdio => new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = _config.Name,
            Command = _config.Command!,
            Arguments = [.. _config.Arguments],
            WorkingDirectory = _config.WorkingDirectory,
            EnvironmentVariables = _config.Environment.ToDictionary(kv => kv.Key, kv => (string?)kv.Value)
        }, _loggerFactory),
        McpTransportKind.Http => new HttpClientTransport(new HttpClientTransportOptions
        {
            Name = _config.Name,
            Endpoint = new Uri(_config.Url!),
            TransportMode = HttpTransportMode.AutoDetect,
            AdditionalHeaders = new Dictionary<string, string>(_config.Headers)
        }, _loggerFactory),
        _ => throw new InvalidOperationException($"Unsupported MCP transport '{_config.Transport}'.")
    };

    /// <summary>A connected client plus the operations currently using it. Fields are guarded by the source's gate.</summary>
    private sealed class ClientLease(McpClient client)
    {
        public McpClient Client { get; } = client;
        public int Active;
        public bool Retired;
        public bool Disposed;
    }
}
