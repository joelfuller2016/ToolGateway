using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ToolGateway.Plugins.ToolAgent.Tools;

/// <summary>
/// Aggregates tools from all configured sources behind gateway-unique names, caches the catalog,
/// and invokes tools with argument checks, timeouts, and output truncation.
/// </summary>
public sealed class ToolRegistry : IAsyncDisposable
{
    /// <summary>Stable message returned to callers when a tool call throws; details are logged only.</summary>
    internal const string ToolCallFailedMessage = "Tool call failed.";

    /// <summary>Stable message reported for a source that failed to list tools; details are logged only.</summary>
    internal const string ToolListingFailedMessage = "Tool listing failed.";

    /// <summary>Minimum catalog age before an unknown tool name may trigger a forced refresh.</summary>
    internal static readonly TimeSpan UnknownToolRefreshInterval = TimeSpan.FromSeconds(10);

    /// <summary>Retry interval for the catalog when at least one source failed to list its tools.</summary>
    private static readonly TimeSpan FailedSourceRetry = TimeSpan.FromSeconds(30);

    private static readonly JsonElement EmptyObjectSchema = ParseElement("""{"type":"object","properties":{}}""");
    private static readonly JsonElement EmptyArguments = ParseElement("{}");

    private readonly IReadOnlyList<IToolSource> _sources;
    private readonly ToolAgentConfig _config;
    private readonly ILogger<ToolRegistry> _logger;
    private readonly TimeProvider _timeProvider;

    // Serializes catalog refreshes. Intentionally never disposed: a refresh may still hold or await it while the
    // registry is being disposed, and SemaphoreSlim only needs disposal when its AvailableWaitHandle has been used.
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private CatalogSnapshot? _snapshot;
    private long _refreshGeneration;
    private int _disposed;

    /// <summary>Creates a registry with one <see cref="McpToolSource"/> per enabled server in configuration.</summary>
    public ToolRegistry(IOptions<ToolAgentConfig> config, ILoggerFactory loggerFactory)
        : this(
            CreateSources(config, loggerFactory),
            config.Value,
            loggerFactory.CreateLogger<ToolRegistry>(),
            TimeProvider.System)
    {
    }

    /// <summary>Creates a registry over explicit sources (used by tests and composition).</summary>
    internal ToolRegistry(
        IReadOnlyList<IToolSource> sources,
        ToolAgentConfig config,
        ILogger<ToolRegistry> logger,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _sources = sources;
        _config = config;
        _logger = logger;
        _timeProvider = timeProvider;
    }

    private static List<IToolSource> CreateSources(IOptions<ToolAgentConfig> config, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        return config.Value.McpServers
            .Where(s => s is { Enabled: true })
            .Select(s => (IToolSource)new McpToolSource(s, loggerFactory))
            .ToList();
    }

    /// <summary>Returns the tool catalog, refreshing it when expired or when <paramref name="forceRefresh"/> is set.</summary>
    /// <exception cref="ObjectDisposedException">The registry has been disposed.</exception>
    public async Task<ToolCatalog> GetCatalogAsync(bool forceRefresh, CancellationToken ct) =>
        (await GetSnapshotAsync(forceRefresh, ct).ConfigureAwait(false)).Catalog;

    /// <summary>
    /// Invokes a gateway tool. Tool-level failures (errors, timeouts, exceptions from the source) are
    /// returned as <see cref="ToolInvocationResult.IsError"/> results so callers can relay them to a model.
    /// </summary>
    /// <exception cref="UnknownToolException">The tool is not in the catalog.</exception>
    /// <exception cref="ToolArgumentException">The arguments are not an object or miss required properties.</exception>
    /// <exception cref="ObjectDisposedException">The registry has been disposed.</exception>
    public async Task<ToolInvocationResult> InvokeAsync(string name, JsonElement arguments, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ThrowIfDisposed();

        var entry = await ResolveAsync(name, ct).ConfigureAwait(false);
        var args = ParseArguments(entry.Descriptor, arguments);

        var sw = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(_config.ToolCallTimeoutSeconds));

        SourceToolResult raw;
        try
        {
            raw = await entry.Source.CallToolAsync(entry.Descriptor.OriginalName, args, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            sw.Stop();
            _logger.LogWarning("Tool {Tool} timed out after {Timeout}s", name, _config.ToolCallTimeoutSeconds);
            return new ToolInvocationResult(name, true,
                $"Tool call timed out after {_config.ToolCallTimeoutSeconds} seconds.", false, sw.Elapsed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Exception text can contain executable paths, working directories, or remote endpoints;
            // it stays in the log and callers get a stable message.
            sw.Stop();
            _logger.LogWarning(ex, "Tool {Tool} failed", name);
            return new ToolInvocationResult(name, true, ToolCallFailedMessage, false, sw.Elapsed);
        }

        sw.Stop();
        var (content, truncated) = Truncate(raw.Text, _config.MaxResultChars);
        return new ToolInvocationResult(name, raw.IsError, content, truncated, sw.Elapsed);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        // Sources coordinate their own in-flight operations (see McpToolSource), so disposing them here does
        // not break a listing or call that is already running.
        foreach (var source in _sources)
        {
            try
            {
                await source.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error disposing tool source {Source}", source.Name);
            }
        }
    }

    /// <summary>Truncates <paramref name="text"/> to <paramref name="maxChars"/>, appending a marker.</summary>
    internal static (string Content, bool Truncated) Truncate(string text, int maxChars)
    {
        text ??= string.Empty;
        if (text.Length <= maxChars)
            return (text, false);

        var omitted = text.Length - maxChars;
        return ($"{text[..maxChars]}\n…[truncated {omitted} characters]", true);
    }

    /// <summary>Ensures the schema is a JSON object with <c>"type":"object"</c>, as function-calling APIs require.</summary>
    internal static JsonElement NormalizeSchema(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object)
            return EmptyObjectSchema;

        if (schema.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String &&
            type.GetString() == "object")
        {
            return schema.Clone();
        }

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "object");
            foreach (var property in schema.EnumerateObject().Where(p => p.Name != "type"))
                property.WriteTo(writer);
            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(buffer.ToArray());
        return document.RootElement.Clone();
    }

    private async Task<CatalogSnapshot> GetSnapshotAsync(bool forceRefresh, CancellationToken ct)
    {
        ThrowIfDisposed();

        // Observed before waiting: a refresh that completes while this call waits for the lock started after the
        // call was made, so its result is fresh enough even for a forced refresh. Concurrent forced refreshes
        // therefore coalesce into one fan-out instead of re-listing every source once per waiter.
        var observedGeneration = Volatile.Read(ref _refreshGeneration);
        var snapshot = _snapshot;
        if (!forceRefresh && snapshot is not null && snapshot.ExpiresAt > _timeProvider.GetUtcNow())
            return snapshot;

        await _refreshLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();

            snapshot = _snapshot;
            if (snapshot is not null &&
                (_refreshGeneration != observedGeneration ||
                 (!forceRefresh && snapshot.ExpiresAt > _timeProvider.GetUtcNow())))
            {
                return snapshot;
            }

            snapshot = await BuildSnapshotAsync(ct).ConfigureAwait(false);
            _snapshot = snapshot;
            Interlocked.Increment(ref _refreshGeneration);
            return snapshot;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private async Task<CatalogEntry> ResolveAsync(string name, CancellationToken ct)
    {
        var snapshot = await GetSnapshotAsync(false, ct).ConfigureAwait(false);
        if (snapshot.Entries.TryGetValue(name, out var entry))
            return entry;

        // The tool may have appeared since the last listing. Refresh once before failing, but never let a stream of
        // unknown names (from callers or hallucinating models) re-list every source on each request.
        if (_timeProvider.GetUtcNow() - snapshot.Catalog.RetrievedAt < UnknownToolRefreshInterval)
            throw new UnknownToolException(name);

        snapshot = await GetSnapshotAsync(true, ct).ConfigureAwait(false);
        return snapshot.Entries.TryGetValue(name, out entry) ? entry : throw new UnknownToolException(name);
    }

    private static Dictionary<string, JsonElement> ParseArguments(ToolDescriptor descriptor, JsonElement arguments)
    {
        if (arguments.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            arguments = EmptyArguments;

        if (arguments.ValueKind != JsonValueKind.Object)
            throw new ToolArgumentException($"Arguments for '{descriptor.Name}' must be a JSON object.");

        var args = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in arguments.EnumerateObject())
            args[property.Name] = property.Value.Clone();

        if (descriptor.InputSchema.ValueKind == JsonValueKind.Object &&
            descriptor.InputSchema.TryGetProperty("required", out var required) &&
            required.ValueKind == JsonValueKind.Array)
        {
            var missing = required.EnumerateArray()
                .Where(r => r.ValueKind == JsonValueKind.String && !args.ContainsKey(r.GetString()!))
                .Select(r => r.GetString()!)
                .ToList();
            if (missing.Count > 0)
            {
                throw new ToolArgumentException(
                    $"Missing required argument(s) for '{descriptor.Name}': {string.Join(", ", missing)}.");
            }
        }

        return args;
    }

    private async Task<CatalogSnapshot> BuildSnapshotAsync(CancellationToken ct)
    {
        var listings = await Task.WhenAll(_sources.Select(async source =>
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(_config.ToolCallTimeoutSeconds));
                var tools = await source.ListToolsAsync(timeout.Token).ConfigureAwait(false);
                return (Source: source, Tools: tools, Error: (string?)null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Details (paths, endpoints) stay in the log; the catalog exposes a stable message.
                _logger.LogWarning(ex, "Tool source {Source} failed to list tools", source.Name);
                return (Source: source, Tools: (IReadOnlyList<SourceTool>)[], Error: ToolListingFailedMessage);
            }
        })).ConfigureAwait(false);

        var entries = new Dictionary<string, CatalogEntry>(StringComparer.Ordinal);
        var statuses = new List<ToolSourceStatus>();

        foreach (var (source, tools, error) in listings)
        {
            var exposed = 0;

            // A gateway name depends only on the source and the tool's own name (see ToolNaming.Qualify), so it keeps
            // calling the same tool across refreshes. If two different tools still map to one name, neither is
            // exposed: which one won would depend on the other tools listed at the time.
            var claims = tools
                .Where(t => !string.IsNullOrWhiteSpace(t.Name))
                .GroupBy(t => ToolNaming.Qualify(source.Name, t.Name), StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal);

            foreach (var claim in claims)
            {
                var name = claim.Key;
                var claimants = claim.DistinctBy(t => t.Name, StringComparer.Ordinal).ToList(); // a repeated listing is one tool
                if (claimants.Count > 1 || entries.ContainsKey(name))
                {
                    _logger.LogWarning("Skipping tool(s) {Tools} from {Source}: they map to the gateway name {Name} more than once",
                        string.Join(", ", claimants.Select(t => t.Name)), source.Name, name);
                    continue;
                }

                var tool = claimants[0];
                var descriptor = new ToolDescriptor(
                    name,
                    source.Name,
                    tool.Name,
                    string.IsNullOrWhiteSpace(tool.Description) ? tool.Name : tool.Description.Trim(),
                    NormalizeSchema(tool.InputSchema));
                entries[name] = new CatalogEntry(descriptor, source);
                exposed++;
            }

            statuses.Add(new ToolSourceStatus(source.Name, error is null, exposed, error));
        }

        var now = _timeProvider.GetUtcNow();
        var ttl = TimeSpan.FromSeconds(_config.ToolListCacheSeconds);
        if (statuses.Any(s => !s.Healthy) && ttl > FailedSourceRetry)
            ttl = FailedSourceRetry;

        var catalog = new ToolCatalog(
            entries.Values.Select(e => e.Descriptor).OrderBy(d => d.Name, StringComparer.Ordinal).ToList(),
            statuses,
            now);

        return new CatalogSnapshot(catalog, entries, now + ttl);
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    private static JsonElement ParseElement(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private sealed record CatalogEntry(ToolDescriptor Descriptor, IToolSource Source);

    private sealed record CatalogSnapshot(
        ToolCatalog Catalog,
        IReadOnlyDictionary<string, CatalogEntry> Entries,
        DateTimeOffset ExpiresAt);
}
