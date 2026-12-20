using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ToolGateway.Plugins.ToolAgent.Tools;

/// <summary>
/// Aggregates tools from all configured sources behind gateway-unique names, caches the catalog,
/// and invokes tools with argument checks, timeouts, and output truncation.
/// </summary>
/// <remarks>
/// <para>
/// Each source has its own cached listing and its own refresh. Resolving a tool waits only for the source that owns
/// it, so a server that does not answer never delays calls to the others, even with <c>ToolListCacheSeconds</c> 0;
/// only the full catalog waits for every source.
/// </para>
/// <para>
/// A source's refresh is shared: callers that need it while it runs join it, and each waits with its own token. A
/// caller that stops waiting (its deadline passed or its request ended) does not cancel the refresh, which still
/// finishes within the listing timeout and records the source, failed or not. Otherwise a server that never answers
/// would let every impatient caller abort the refresh, and the failure would never be recorded.
/// </para>
/// </remarks>
public sealed class ToolRegistry : IAsyncDisposable
{
    /// <summary>Stable message returned to callers when a tool call throws; details are logged only.</summary>
    internal const string ToolCallFailedMessage = "Tool call failed.";

    /// <summary>Stable message reported for a source that failed to list tools; details are logged only.</summary>
    internal const string ToolListingFailedMessage = "Tool listing failed.";

    /// <summary>Minimum catalog age before an unknown tool name may trigger a forced refresh.</summary>
    internal static readonly TimeSpan UnknownToolRefreshInterval = TimeSpan.FromSeconds(10);

    /// <summary>Retry interval for a source that failed to list its tools.</summary>
    private static readonly TimeSpan FailedSourceRetry = TimeSpan.FromSeconds(30);

    private static readonly JsonElement EmptyObjectSchema = ParseElement("""{"type":"object","properties":{}}""");
    private static readonly JsonElement EmptyArguments = ParseElement("{}");

    private readonly IReadOnlyList<IToolSource> _sources;
    private readonly IReadOnlyList<SourceCatalog> _catalogs;                  // one per source, in source order
    private readonly Dictionary<string, SourceCatalog> _catalogsByPrefix;    // by the source part of gateway names
    private readonly ToolAgentConfig _config;
    private readonly ILogger<ToolRegistry> _logger;
    private readonly TimeProvider _timeProvider;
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
        _catalogs = sources.Select(s => new SourceCatalog(s)).ToList();

        // A gateway name starts with its source's sanitized name and the separator; source names hold no underscore.
        _catalogsByPrefix = new Dictionary<string, SourceCatalog>(StringComparer.Ordinal);
        foreach (var catalog in _catalogs)
            _catalogsByPrefix.TryAdd(ToolNaming.Sanitize(catalog.Source.Name), catalog);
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

    /// <summary>
    /// Returns the tool catalog of every source, refreshing each source whose listing expired, or all of them when
    /// <paramref name="forceRefresh"/> is set.
    /// </summary>
    /// <remarks>Cancelling <paramref name="ct"/> stops this wait only; refreshes it started continue (see the class remarks).</remarks>
    /// <exception cref="ObjectDisposedException">The registry has been disposed.</exception>
    public async Task<ToolCatalog> GetCatalogAsync(bool forceRefresh, CancellationToken ct)
    {
        ThrowIfDisposed();
        var snapshots = await Task.WhenAll(_catalogs.Select(c => GetSnapshotAsync(c, forceRefresh, ct))).ConfigureAwait(false);

        // Sources cannot share a gateway name (names start with the source's name), but the first source wins if two
        // misconfigured ones do.
        var tools = snapshots.SelectMany(s => s.Tools).DistinctBy(t => t.Name, StringComparer.Ordinal)
            .OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
        var retrievedAt = snapshots.Length == 0 ? _timeProvider.GetUtcNow() : snapshots.Min(s => s.RetrievedAt);
        return new ToolCatalog(tools, [.. snapshots.Select(s => s.Status)], retrievedAt);
    }

    /// <summary>
    /// Which sources have listed their tools, failed, or not answered yet (a refresh is in flight), by name in order.
    /// The MCP health check reports them when it stops waiting for the catalog.
    /// </summary>
    internal ListingProgress GetListingProgress()
    {
        var listed = new List<string>();
        var failed = new List<string>();
        var pending = new List<string>();
        foreach (var catalog in _catalogs)
        {
            bool refreshing;
            lock (catalog.Gate)
                refreshing = catalog.Refresh is not null;
            var snapshot = Volatile.Read(ref catalog.Snapshot);
            (refreshing || snapshot is null ? pending : snapshot.Status.Healthy ? listed : failed).Add(catalog.Source.Name);
        }

        return new ListingProgress([.. listed.Order(StringComparer.Ordinal)], [.. failed.Order(StringComparer.Ordinal)],
            [.. pending.Order(StringComparer.Ordinal)]);
    }

    /// <summary>
    /// Invokes a gateway tool. Tool-level failures (errors, timeouts, exceptions from the source) are
    /// returned as <see cref="ToolInvocationResult.IsError"/> results so callers can relay them to a model.
    /// A timeout is reported only when the tool-call deadline expired; a cancellation the source raised on
    /// its own is a failed call.
    /// </summary>
    /// <exception cref="UnknownToolException">
    /// The tool is not in the catalog, or <paramref name="name"/> cannot be a gateway tool name (for example blank).
    /// </exception>
    /// <exception cref="ToolArgumentException">The arguments are not an object or miss required properties.</exception>
    /// <exception cref="ObjectDisposedException">The registry has been disposed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled.</exception>
    public async Task<ToolInvocationResult> InvokeAsync(string name, JsonElement arguments, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(name);
        ThrowIfDisposed();

        // Every catalog name is a valid function name, so any other name (blank, spaces, dots) is unknown without a
        // lookup and never causes a refresh. Route values reach here as typed, for example /v1/tools/%20/invoke.
        if (!ToolNaming.IsValid(name))
            throw new UnknownToolException(name);

        // One budget covers the whole invocation: resolving the name, which can wait for a catalog refresh, and the call.
        var sw = Stopwatch.StartNew();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(_config.ToolCallTimeoutSeconds));

        CatalogEntry entry;
        try
        {
            entry = await ResolveAsync(name, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            return TimedOut(name, sw);
        }

        var args = ParseArguments(entry.Descriptor, arguments);

        SourceToolResult raw;
        Task<SourceToolResult>? call = null;
        try
        {
            // Resolution may have used up the budget; a tool operation is never started after it has expired.
            deadline.Token.ThrowIfCancellationRequested();

            // The call runs on its own task, so the source's synchronous work (the stdio transport starts its server
            // process synchronously while reconnecting) cannot hold this wait. The wait is bounded as well as the
            // token, so a source that ignores it, or is slow to clean up after it, cannot hold the call past its budget.
            call = Task.Run(() => entry.Source.CallToolAsync(entry.Descriptor.OriginalName, args, deadline.Token), deadline.Token);
            raw = await call.WaitAsync(deadline.Token).ConfigureAwait(false);

            // A result that arrived only as the budget ran out does not count.
            deadline.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            return TimedOut(name, sw);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Includes a cancellation that neither the caller nor the deadline requested. Exception text can contain
            // executable paths, working directories, or remote endpoints; it stays in the log and callers get a
            // stable message.
            sw.Stop();
            _logger.LogWarning(ex, "Tool {Tool} failed", name);
            return new ToolInvocationResult(name, true, ToolCallFailedMessage, false, sw.Elapsed) { HasTextContent = false };
        }
        finally
        {
            // Abandoned at the deadline or by the caller, the call may still finish; the source keeps owning it.
            ObserveIfRunning(call);
        }

        sw.Stop();
        var (content, truncated) = Truncate(raw.Text, _config.MaxResultChars);
        return new ToolInvocationResult(name, raw.IsError, content, truncated, sw.Elapsed) { HasTextContent = raw.HasTextContent };
    }

    private ToolInvocationResult TimedOut(string name, Stopwatch sw)
    {
        sw.Stop();
        _logger.LogWarning("Tool {Tool} timed out after {Timeout}s", name, _config.ToolCallTimeoutSeconds);
        return new ToolInvocationResult(name, true,
            $"Tool call timed out after {_config.ToolCallTimeoutSeconds} seconds.", false, sw.Elapsed)
        { HasTextContent = false };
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

    private async Task<SourceSnapshot> GetSnapshotAsync(SourceCatalog catalog, bool forceRefresh, CancellationToken ct)
    {
        ThrowIfDisposed();

        var snapshot = Volatile.Read(ref catalog.Snapshot);
        if (!forceRefresh && snapshot is not null && snapshot.ExpiresAt > _timeProvider.GetUtcNow())
            return snapshot;

        // A caller that has already given up does not start a refresh it would never wait for.
        ct.ThrowIfCancellationRequested();

        // A refresh in flight is joined even by a forced refresh, since it is listing the source now, so concurrent
        // callers cause one listing instead of one per caller.
        TaskCompletionSource<SourceSnapshot>? started = null;
        Task<SourceSnapshot> refresh;
        lock (catalog.Gate)
        {
            if (catalog.Refresh is null)
            {
                started = new TaskCompletionSource<SourceSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
                catalog.Refresh = started.Task;
            }

            refresh = catalog.Refresh;
        }

        if (started is not null)
            _ = RefreshAsync(catalog, started);

        // Waiting with the caller's token does not cancel the shared refresh (see the class remarks).
        return await refresh.WaitAsync(ct).ConfigureAwait(false);
    }

    private async Task RefreshAsync(SourceCatalog catalog, TaskCompletionSource<SourceSnapshot> completion)
    {
        SourceSnapshot? snapshot = null;
        Exception? failure = null;
        try
        {
            snapshot = await ListAsync(catalog.Source).ConfigureAwait(false);
            Volatile.Write(ref catalog.Snapshot, snapshot);
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        // Cleared before completing, so a caller that continues and forces another refresh starts a new one.
        lock (catalog.Gate)
            catalog.Refresh = null;

        if (failure is null)
            completion.SetResult(snapshot!);
        else
            completion.SetException(failure);
    }

    private async Task<CatalogEntry> ResolveAsync(string name, CancellationToken ct)
    {
        // Only the source the name belongs to is consulted, so an unrelated source that does not answer costs the call
        // nothing. A name with no known source prefix cannot be in any catalog.
        var separator = name.IndexOf(ToolNaming.Separator, StringComparison.Ordinal);
        if (separator <= 0 || !_catalogsByPrefix.TryGetValue(name[..separator], out var catalog))
            throw new UnknownToolException(name);

        var snapshot = await GetSnapshotAsync(catalog, false, ct).ConfigureAwait(false);
        if (snapshot.Entries.TryGetValue(name, out var entry))
            return entry;

        // The tool may have appeared since the last listing. Refresh once before failing, but never let a stream of
        // unknown names (from callers or hallucinating models) re-list the source on each request.
        if (_timeProvider.GetUtcNow() - snapshot.RetrievedAt < UnknownToolRefreshInterval)
            throw new UnknownToolException(name);

        snapshot = await GetSnapshotAsync(catalog, true, ct).ConfigureAwait(false);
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

    private async Task<SourceSnapshot> ListAsync(IToolSource source)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(_config.ToolCallTimeoutSeconds));
        Task<IReadOnlyList<SourceTool>>? listing = null;
        IReadOnlyList<SourceTool> tools;
        string? error = null;
        try
        {
            // The listing runs on its own task, so the source's synchronous work (the stdio transport starts its server
            // process synchronously while connecting) cannot hold this wait or the other sources. The wait is bounded
            // as well as the token: a source that ignores the token, or is slow to clean up after it, is recorded as
            // failed at its timeout, and a listing that arrived only as the timeout fired does not count.
            listing = Task.Run(() => source.ListToolsAsync(timeout.Token), timeout.Token);
            tools = await listing.WaitAsync(timeout.Token).ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
        }
        catch (Exception ex)
        {
            ObserveIfRunning(listing);
            tools = [];
            error = ToolListingFailedMessage;

            // Details (paths, endpoints) stay in the log; the catalog exposes a stable message.
            if (timeout.IsCancellationRequested)
                _logger.LogWarning("Tool source {Source} did not list its tools within {Timeout}s", source.Name, _config.ToolCallTimeoutSeconds);
            else
                _logger.LogWarning(ex, "Tool source {Source} failed to list tools", source.Name);
        }

        var entries = new Dictionary<string, CatalogEntry>(StringComparer.Ordinal);

        // A gateway name depends only on the source and the tool's own name (see ToolNaming.Qualify), so it keeps
        // calling the same tool across refreshes. If two different tools still map to one name, neither is exposed:
        // which one won would depend on the other tools listed at the time.
        var claims = tools
            .Where(t => !string.IsNullOrWhiteSpace(t.Name))
            .GroupBy(t => ToolNaming.Qualify(source.Name, t.Name), StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal);

        foreach (var claim in claims)
        {
            var name = claim.Key;
            var claimants = claim.DistinctBy(t => t.Name, StringComparer.Ordinal).ToList(); // a repeated listing is one tool
            if (claimants.Count > 1)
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
        }

        var now = _timeProvider.GetUtcNow();
        var ttl = TimeSpan.FromSeconds(_config.ToolListCacheSeconds);
        if (error is not null && ttl > FailedSourceRetry)
            ttl = FailedSourceRetry;

        return new SourceSnapshot(
            new ToolSourceStatus(source.Name, error is null, entries.Count, error),
            [.. entries.Values.Select(e => e.Descriptor).OrderBy(d => d.Name, StringComparer.Ordinal)],
            entries,
            now,
            now + ttl);
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    // An operation abandoned at its deadline keeps running in the source; observe its outcome so a later failure is
    // not reported as an unobserved task exception.
    private static void ObserveIfRunning(Task? operation)
    {
        if (operation is { IsCompleted: false })
        {
            _ = operation.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private static JsonElement ParseElement(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private sealed record CatalogEntry(ToolDescriptor Descriptor, IToolSource Source);

    /// <summary>Source names, in order, by how far their listing got.</summary>
    internal sealed record ListingProgress(IReadOnlyList<string> Listed, IReadOnlyList<string> Failed, IReadOnlyList<string> Pending);

    /// <summary>One source's cached listing and the refresh in flight for it, if any.</summary>
    private sealed class SourceCatalog(IToolSource source)
    {
        public IToolSource Source { get; } = source;

        public object Gate { get; } = new();

        public SourceSnapshot? Snapshot; // read and written with Volatile

        public Task<SourceSnapshot>? Refresh; // guarded by Gate
    }

    private sealed record SourceSnapshot(
        ToolSourceStatus Status,
        IReadOnlyList<ToolDescriptor> Tools,
        IReadOnlyDictionary<string, CatalogEntry> Entries,
        DateTimeOffset RetrievedAt,
        DateTimeOffset ExpiresAt);
}
