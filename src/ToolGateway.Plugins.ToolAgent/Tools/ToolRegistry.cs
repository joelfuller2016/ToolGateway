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
    /// <summary>Retry interval for the catalog when at least one source failed to list its tools.</summary>
    private static readonly TimeSpan FailedSourceRetry = TimeSpan.FromSeconds(30);

    private static readonly JsonElement EmptyObjectSchema =
        JsonDocument.Parse("""{"type":"object","properties":{}}""").RootElement.Clone();

    private readonly IReadOnlyList<IToolSource> _sources;
    private readonly ToolAgentConfig _config;
    private readonly ILogger<ToolRegistry> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private CatalogSnapshot? _snapshot;

    /// <summary>Creates a registry with one <see cref="McpToolSource"/> per enabled server in configuration.</summary>
    public ToolRegistry(IOptions<ToolAgentConfig> config, ILoggerFactory loggerFactory)
        : this(
            config.Value.McpServers.Where(s => s.Enabled).Select(s => (IToolSource)new McpToolSource(s, loggerFactory)).ToList(),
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
        _sources = sources;
        _config = config;
        _logger = logger;
        _timeProvider = timeProvider;
    }

    /// <summary>Returns the tool catalog, refreshing it when expired or when <paramref name="forceRefresh"/> is set.</summary>
    public async Task<ToolCatalog> GetCatalogAsync(bool forceRefresh, CancellationToken ct)
    {
        var snapshot = _snapshot;
        if (!forceRefresh && snapshot is not null && snapshot.ExpiresAt > _timeProvider.GetUtcNow())
            return snapshot.Catalog;

        await _refreshLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            snapshot = _snapshot;
            if (!forceRefresh && snapshot is not null && snapshot.ExpiresAt > _timeProvider.GetUtcNow())
                return snapshot.Catalog;

            snapshot = await BuildSnapshotAsync(ct).ConfigureAwait(false);
            _snapshot = snapshot;
            return snapshot.Catalog;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    /// <summary>
    /// Invokes a gateway tool. Tool-level failures (errors, timeouts, exceptions from the source) are
    /// returned as <see cref="ToolInvocationResult.IsError"/> results so callers can relay them to a model.
    /// </summary>
    /// <exception cref="UnknownToolException">The tool is not in the catalog.</exception>
    /// <exception cref="ToolArgumentException">The arguments are not an object or miss required properties.</exception>
    public async Task<ToolInvocationResult> InvokeAsync(string name, JsonElement arguments, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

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
            sw.Stop();
            _logger.LogWarning(ex, "Tool {Tool} failed", name);
            return new ToolInvocationResult(name, true, $"Tool call failed: {ex.Message}", false, sw.Elapsed);
        }

        sw.Stop();
        var (content, truncated) = Truncate(raw.Text, _config.MaxResultChars);
        return new ToolInvocationResult(name, raw.IsError, content, truncated, sw.Elapsed);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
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

        _refreshLock.Dispose();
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

    private async Task<CatalogEntry> ResolveAsync(string name, CancellationToken ct)
    {
        var catalog = await GetCatalogAsync(false, ct).ConfigureAwait(false);
        if (_snapshot?.Entries.TryGetValue(name, out var entry) == true)
            return entry;

        // The tool may have appeared since the last listing; refresh once before failing.
        await GetCatalogAsync(true, ct).ConfigureAwait(false);
        if (_snapshot?.Entries.TryGetValue(name, out entry) == true)
            return entry;

        _ = catalog;
        throw new UnknownToolException(name);
    }

    private static Dictionary<string, JsonElement> ParseArguments(ToolDescriptor descriptor, JsonElement arguments)
    {
        if (arguments.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            arguments = EmptyObjectSchema.GetProperty("properties");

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
                _logger.LogWarning(ex, "Tool source {Source} failed to list tools", source.Name);
                return (Source: source, Tools: (IReadOnlyList<SourceTool>)[], Error: ex.Message);
            }
        })).ConfigureAwait(false);

        var entries = new Dictionary<string, CatalogEntry>(StringComparer.Ordinal);
        var statuses = new List<ToolSourceStatus>();

        foreach (var (source, tools, error) in listings)
        {
            var exposed = 0;

            // Tools whose names are already valid claim their exact qualified name first, so a tool
            // named "get_weather" is never displaced by "get.weather" (which sanitizes to the same
            // name) and models calling the obvious name reach the obvious tool.
            var ordered = tools
                .OrderBy(t => ToolNaming.IsValid(t.Name) ? 0 : 1)
                .ThenBy(t => t.Name, StringComparer.Ordinal);

            foreach (var tool in ordered)
            {
                if (string.IsNullOrWhiteSpace(tool.Name))
                    continue;

                var name = ToolNaming.Qualify(source.Name, tool.Name);
                if (entries.ContainsKey(name))
                    name = ToolNaming.Disambiguate(name, $"{source.Name}/{tool.Name}");
                if (entries.ContainsKey(name))
                {
                    _logger.LogWarning("Skipping tool {Tool} from {Source}: name collision", tool.Name, source.Name);
                    continue;
                }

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

        return JsonDocument.Parse(buffer.ToArray()).RootElement.Clone();
    }

    private sealed record CatalogEntry(ToolDescriptor Descriptor, IToolSource Source);

    private sealed record CatalogSnapshot(
        ToolCatalog Catalog,
        IReadOnlyDictionary<string, CatalogEntry> Entries,
        DateTimeOffset ExpiresAt);
}
