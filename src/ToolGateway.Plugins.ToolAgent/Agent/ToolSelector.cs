using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.Agent;

/// <summary>Tools chosen for one request and how they were chosen.</summary>
/// <param name="Tools">Selected tools, in the order offered to the model.</param>
/// <param name="Method"><c>all</c>, <c>embedding</c>, <c>lexical</c>, <c>lexical-fallback</c>, or <c>none</c>.</param>
public sealed record ToolSelection(IReadOnlyList<ToolDescriptor> Tools, string Method);

/// <summary>
/// Chooses the few tools most relevant to a request so small models are not shown the whole catalog.
/// Uses embedding similarity when configured (tool vectors are cached per embedding model) and falls
/// back to keyword overlap when embeddings are unavailable.
/// </summary>
public sealed partial class ToolSelector
{
    private const int MaxCachedVectors = 4096;

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "the", "and", "for", "with", "what", "when", "where", "which", "who", "how", "this", "that", "from",
        "into", "your", "you", "are", "can", "please", "use", "using", "tool", "tools", "get", "set", "current",
        "now", "give", "tell", "show", "about", "does", "did", "has", "have", "any", "all", "some", "want", "need"
    };

    private readonly IEmbeddingClient _embeddings;
    private readonly AgentOptions _options;
    private readonly ILogger<ToolSelector> _logger;
    private readonly ConcurrentDictionary<string, float[]> _toolVectors = new(StringComparer.Ordinal);

    /// <summary>Creates the selector.</summary>
    public ToolSelector(IEmbeddingClient embeddings, IOptions<ToolAgentConfig> config, ILogger<ToolSelector> logger)
    {
        _embeddings = embeddings;
        _options = config.Value.Agent;
        _logger = logger;
    }

    /// <summary>Selects up to <see cref="AgentOptions.MaxToolsPerRequest"/> tools (plus always-included tools) for <paramref name="query"/>.</summary>
    public async Task<ToolSelection> SelectAsync(IReadOnlyList<ToolDescriptor> tools, string query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tools);
        var limit = _options.MaxToolsPerRequest;

        if (tools.Count <= limit)
            return new ToolSelection(tools, "all");

        var always = tools.Where(t => _options.AlwaysIncludeTools.Contains(t.Name, StringComparer.Ordinal)).ToList();
        if (string.IsNullOrWhiteSpace(query))
            return new ToolSelection(always, "none");

        IReadOnlyList<ToolDescriptor> ranked;
        string method;
        if (_embeddings.IsConfigured)
        {
            try
            {
                ranked = await RankByEmbeddingAsync(tools, query, ct).ConfigureAwait(false);
                method = "embedding";
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Embedding tool selection failed; falling back to keyword matching");
                ranked = RankLexically(tools, query);
                method = "lexical-fallback";
            }
        }
        else
        {
            ranked = RankLexically(tools, query);
            method = "lexical";
        }

        var selected = new List<ToolDescriptor>(always);
        var names = new HashSet<string>(always.Select(t => t.Name), StringComparer.Ordinal);
        var capacity = Math.Max(limit, always.Count);
        foreach (var tool in ranked)
        {
            if (selected.Count >= capacity)
                break;
            if (names.Add(tool.Name))
                selected.Add(tool);
        }

        return new ToolSelection(selected, method);
    }

    /// <summary>Ranks tools by keyword overlap with the query; tools with no overlap are excluded.</summary>
    internal static IReadOnlyList<ToolDescriptor> RankLexically(IReadOnlyList<ToolDescriptor> tools, string query)
    {
        var queryTokens = Tokenize(query);
        if (queryTokens.Count == 0)
            return [];

        return tools
            .Select(tool => (Tool: tool, Score: Tokenize($"{tool.Name} {tool.Description}").Count(queryTokens.Contains)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Tool.Name, StringComparer.Ordinal)
            .Select(x => x.Tool)
            .ToList();
    }

    /// <summary>Lowercase alphanumeric tokens of length ≥ 3, excluding stop words.</summary>
    internal static HashSet<string> Tokenize(string text)
    {
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in TokenPattern().Matches(text.ToLowerInvariant()))
        {
            if (match.Value.Length >= 3 && !StopWords.Contains(match.Value))
                tokens.Add(match.Value);
        }

        return tokens;
    }

    private async Task<IReadOnlyList<ToolDescriptor>> RankByEmbeddingAsync(
        IReadOnlyList<ToolDescriptor> tools, string query, CancellationToken ct)
    {
        if (_toolVectors.Count > MaxCachedVectors)
            _toolVectors.Clear();

        // Cache hits are copied locally: a concurrent request may clear the shared cache while this one awaits.
        var keys = tools.Select(CacheKey).ToArray();
        var toolVectors = new float[tools.Count][];
        var missing = new List<int>();
        for (var i = 0; i < tools.Count; i++)
        {
            if (_toolVectors.TryGetValue(keys[i], out var cached))
                toolVectors[i] = cached;
            else
                missing.Add(i);
        }

        // One call embeds the query together with any tools not yet cached.
        var inputs = new List<string>(missing.Count + 1) { query };
        inputs.AddRange(missing.Select(i => ToolText(tools[i])));
        var vectors = await _embeddings.EmbedAsync(inputs, ct).ConfigureAwait(false);
        if (vectors.Length != inputs.Count)
            throw new InferenceException($"Embedding client returned {vectors.Length} vectors for {inputs.Count} inputs.");

        // The whole batch is checked before any of it is cached: a vector of the wrong size would otherwise stay in
        // the cache and fail every later request, even after the embedding service recovers.
        var dimension = vectors[0]?.Length ?? 0;
        if (dimension == 0 || vectors.Any(v => v is null || v.Length != dimension))
        {
            throw new InferenceException(
                $"Embedding client returned vectors of different sizes ({string.Join(", ", vectors.Select(v => v?.Length ?? 0).Distinct())}).");
        }

        // A zero vector has no direction, so every tool would score the same and the order would be alphabetical; a
        // NaN or infinity makes every score meaningless. Either way keyword matching chooses better.
        if (vectors.Any(v => !VectorMath.HasDirection(v)))
            throw new InferenceException("Embedding client returned a zero vector or one with values that are not finite numbers.");

        for (var j = 0; j < missing.Count; j++)
        {
            _toolVectors[keys[missing[j]]] = vectors[j + 1];
            toolVectors[missing[j]] = vectors[j + 1];
        }

        // Vectors cached before the model behind EmbeddingModel changed size cannot be compared with the new query
        // vector. They are dropped (only if still the same entry), so the next request embeds those tools again.
        var stale = Enumerable.Range(0, tools.Count).Where(i => toolVectors[i].Length != dimension).ToList();
        if (stale.Count > 0)
        {
            foreach (var i in stale)
                _toolVectors.TryRemove(new KeyValuePair<string, float[]>(keys[i], toolVectors[i]));
            throw new InferenceException(
                $"{stale.Count} cached tool embedding(s) have {toolVectors[stale[0]].Length} dimensions but the embedding model now returns {dimension}; they will be embedded again.");
        }

        var queryVector = vectors[0];
        return tools
            .Select((tool, i) => (Tool: tool, Score: VectorMath.Dot(queryVector, toolVectors[i])))
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Tool.Name, StringComparer.Ordinal)
            .Select(x => x.Tool)
            .ToList();
    }

    private string CacheKey(ToolDescriptor tool) => $"{_options.EmbeddingModel}\n{tool.Name}\n{tool.Description}";

    private static string ToolText(ToolDescriptor tool) =>
        $"{tool.Name.Replace("__", " ", StringComparison.Ordinal).Replace('_', ' ')}: {tool.Description}";

    [GeneratedRegex("[a-z0-9]+")]
    private static partial Regex TokenPattern();
}
