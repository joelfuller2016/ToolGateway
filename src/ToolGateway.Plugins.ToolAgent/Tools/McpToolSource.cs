using System.Text.Json;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace ToolGateway.Plugins.ToolAgent.Tools;

/// <summary>
/// Tool source backed by an MCP server over stdio or HTTP. The client connects lazily, and a
/// failed connection is discarded so the next call reconnects.
/// </summary>
public sealed class McpToolSource : IToolSource
{
    private readonly McpServerConfig _config;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private McpClient? _client;
    private bool _disposed;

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
        var client = await GetClientAsync(ct).ConfigureAwait(false);
        try
        {
            var tools = await client.ListToolsAsync(cancellationToken: ct).ConfigureAwait(false);
            var names = FilterToolNames(tools.Select(t => t.Name), _config.IncludeTools, _config.ExcludeTools);
            return tools
                .Where(t => names.Contains(t.Name))
                .Select(t => new SourceTool(t.Name, t.Description, t.ProtocolTool.InputSchema))
                .ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            await ResetClientAsync(client).ConfigureAwait(false);
            throw;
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

        var client = await GetClientAsync(ct).ConfigureAwait(false);
        try
        {
            var args = arguments.ToDictionary(kv => kv.Key, kv => (object?)kv.Value, StringComparer.Ordinal);
            var result = await client.CallToolAsync(toolName, args, cancellationToken: ct).ConfigureAwait(false);
            return new SourceToolResult(result.IsError == true, RenderContent(result));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Transport-level failure: drop the client so the next call reconnects.
            await ResetClientAsync(client).ConfigureAwait(false);
            throw;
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
    internal static string RenderContent(CallToolResult result)
    {
        var parts = new List<string>();
        foreach (var block in result.Content)
        {
            parts.Add(block switch
            {
                TextContentBlock text => text.Text,
                _ => $"[{block.Type} content omitted]"
            });
        }

        if (parts.Count == 0 && result.StructuredContent is { } structured)
            parts.Add(structured.ToString());

        return string.Join("\n", parts);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;

        await _connectLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_client is not null)
            {
                await _client.DisposeAsync().ConfigureAwait(false);
                _client = null;
            }
        }
        finally
        {
            _connectLock.Release();
            _connectLock.Dispose();
        }
    }

    private async Task<McpClient> GetClientAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_client is { } existing)
            return existing;

        await _connectLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_client is not null)
                return _client;

            _logger.LogInformation("Connecting to MCP server {Server} over {Transport}", _config.Name, _config.Transport);
            _client = await McpClient.CreateAsync(CreateTransport(), loggerFactory: _loggerFactory, cancellationToken: ct)
                .ConfigureAwait(false);
            return _client;
        }
        finally
        {
            _connectLock.Release();
        }
    }

    private async Task ResetClientAsync(McpClient failed)
    {
        await _connectLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!ReferenceEquals(_client, failed))
                return;
            _client = null;
        }
        finally
        {
            _connectLock.Release();
        }

        try
        {
            await failed.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error disposing failed MCP client for {Server}", _config.Name);
        }

        _logger.LogWarning("MCP server {Server} connection reset; it will reconnect on next use", _config.Name);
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
}
