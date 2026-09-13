using ToolGateway.Contracts;

namespace ToolGateway.Plugins.SelfImprover;

/// <summary>
/// Configuration for the Self-Improver AI plugin, controlling ZeroRouter connectivity,
/// model selection, refinement behavior, and feature flags.
/// </summary>
public sealed class SelfImproverConfig : IPluginConfig
{
    /// <inheritdoc />
    public bool Enabled { get; set; } = false;

    /// <inheritdoc />
    public string? RepositoryUrl { get; set; }

    /// <inheritdoc />
    public string? LocalPath { get; set; }

    /// <inheritdoc />
    public string? Version { get; set; }

    /// <inheritdoc />
    public string? PostInstallCommand { get; set; }

    /// <summary>
    /// Base URL of the ZeroRouter OpenAI-compatible API.
    /// </summary>
    public string ZeroRouterUrl { get; set; } = "http://localhost:5256";

    /// <summary>Optional outbound ZeroRouter client credential. Configure through a protected provider.</summary>
    public string? ZeroRouterApiKey { get; set; }

    /// <summary>Total completions across a workflow and all nested workflows (1-32).</summary>
    public int MaxModelCalls { get; set; } = 8;

    /// <summary>Total workflow deadline in seconds (1-1800).</summary>
    public int RequestTimeoutSeconds { get; set; } = 600;

    /// <summary>
    /// Default model to use for AI completions. Use "auto" to let ZeroRouter select.
    /// </summary>
    public string DefaultModel { get; set; } = "auto";

    /// <summary>
    /// Maximum number of refine-critique-improve iterations in the self-refine loop.
    /// </summary>
    public int MaxRefineIterations { get; set; } = 3;

    /// <summary>
    /// Score threshold (0-100) at which the refine loop can stop early.
    /// </summary>
    public int ScoreThreshold { get; set; } = 80;

    /// <summary>
    /// Temperature for AI completions. Lower values produce more deterministic output.
    /// </summary>
    public double Temperature { get; set; } = 0.7;

    /// <summary>
    /// Maximum tokens for AI completion responses.
    /// </summary>
    public int MaxTokens { get; set; } = 4096;

    /// <summary>
    /// Whether to enable the research endpoint for web search and knowledge retrieval.
    /// </summary>
    public bool EnableResearch { get; set; } = true;

    /// <summary>Qualified shared-catalog fetch tool, accepting a url and max_length.</summary>
    public string ResearchFetchTool { get; set; } = "fetch__fetch";

    /// <summary>Source-count budget for explicit sourced research (hard ceiling: 8).</summary>
    public int MaxResearchSources { get; set; } = 4;

    /// <summary>Maximum text per retrieved source (hard ceiling: 12000).</summary>
    public int MaxResearchSourceChars { get; set; } = 6000;

    /// <summary>
    /// Whether to enable the memory subsystem for cross-session knowledge persistence.
    /// </summary>
    public bool EnableMemory { get; set; } = true;

    /// <summary>
    /// Number of days to retain process logs before cleanup.
    /// </summary>
    public int LogRetentionDays { get; set; } = 30;

    /// <summary>
    /// Hours before cached research results expire and need re-fetching.
    /// </summary>
    public int ResearchCacheTTLHours { get; set; } = 24;

    /// <summary>
    /// Maximum time in seconds to wait for a ZeroRouter completion request.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 120;
}
