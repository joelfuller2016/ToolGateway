namespace ToolGateway.Plugins.ToolAgent.Agent;

/// <summary>
/// Settings for the server-side tool agent behind <c>POST /v1/chat/completions</c>
/// (<c>Plugins:ToolAgent:Agent</c>).
/// </summary>
public sealed class AgentOptions
{
    /// <summary>System prompt added when tools are offered; tuned for small local models.</summary>
    public const string DefaultSystemPrompt =
        "You can call tools. Call a tool only when it is needed to answer. " +
        "Use arguments that match the tool's JSON schema exactly. " +
        "When tool results arrive, answer the user concisely using them. " +
        "If a tool returns an error, correct the arguments and retry once, or answer without that tool.";

    /// <summary>When false, the chat-completions surface returns 503.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>OpenAI-compatible base URL used for inference (ZeroRouter by default); <c>/chat/completions</c> is appended.</summary>
    public string InferenceBaseUrl { get; set; } = "http://localhost:5256/v1";

    /// <summary>Optional bearer token for the inference endpoint. Never logged.</summary>
    public string? InferenceApiKey { get; set; }

    /// <summary>Timeout for a single inference call.</summary>
    public int InferenceTimeoutSeconds { get; set; } = 300;

    /// <summary>Total chat-completion calls per agent request, including the final answer.</summary>
    public int MaxModelCalls { get; set; } = 6;

    /// <summary>Total deadline covering catalog selection, tools and inference.</summary>
    public int RequestTimeoutSeconds { get; set; } = 600;

    /// <summary>Models exposed to clients and the upstream model each maps to.</summary>
    public List<AgentModelConfig> Models { get; set; } = [];

    /// <summary>Model used when a request omits <c>model</c>.</summary>
    public string? DefaultModelId { get; set; }

    /// <summary>When true, unknown model ids are forwarded upstream verbatim instead of returning 404.</summary>
    public bool AllowUnlistedModels { get; set; }

    /// <summary>Ollama base URL for <c>/api/embed</c>. Null or empty disables embedding-based tool selection.</summary>
    public string? EmbeddingBaseUrl { get; set; } = "http://localhost:11434";

    /// <summary>Embedding model name.</summary>
    public string? EmbeddingModel { get; set; } = "embeddinggemma";

    /// <summary>Maximum tools offered to the model per request (small models degrade with many tools).</summary>
    public int MaxToolsPerRequest { get; set; } = 8;

    /// <summary>Gateway tool names always offered in addition to the selected tools.</summary>
    public List<string> AlwaysIncludeTools { get; set; } = [];

    /// <summary>Maximum inference rounds that may request tools before a final answer is forced.</summary>
    public int MaxToolRounds { get; set; } = 5;

    /// <summary>Maximum tool calls executed from a single model step; extra calls are answered as skipped.</summary>
    public int MaxToolCallsPerRound { get; set; } = 8;

    /// <summary>
    /// Number of invalid tool calls (unknown tool, malformed or missing arguments) after which tools are withheld for
    /// the rest of the request. Must be at least 1.
    /// </summary>
    public int MaxInvalidToolCalls { get; set; } = 3;

    /// <summary>Interval between SSE keep-alive comments while a streamed agent run is working.</summary>
    public TimeSpan StreamKeepAliveInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Temperature applied to tool rounds when the client does not specify one.</summary>
    public double? ToolRoundTemperature { get; set; } = 0.2;

    /// <summary>System prompt prepended when tools are offered. Empty disables it.</summary>
    public string? SystemPrompt { get; set; } = DefaultSystemPrompt;
}

/// <summary>A model exposed through <c>/v1/models</c>.</summary>
public sealed class AgentModelConfig
{
    /// <summary>Id clients send in <c>model</c>.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Upstream model id sent to the inference endpoint (for ZeroRouter: <c>provider/model</c>).</summary>
    public string InferenceModel { get; set; } = string.Empty;

    /// <summary>Optional description returned by <c>/v1/models</c>.</summary>
    public string? Description { get; set; }

    /// <summary>Per-model override of <see cref="AgentOptions.MaxToolRounds"/>.</summary>
    public int? MaxToolRounds { get; set; }
}

/// <summary>Validates <see cref="AgentOptions"/>.</summary>
public static class AgentOptionsValidator
{
    private static readonly TimeSpan MinKeepAlive = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan MaxKeepAlive = TimeSpan.FromMinutes(5);

    /// <summary>Returns human-readable errors; an empty list means the options are valid.</summary>
    public static IReadOnlyList<string> Validate(AgentOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = new List<string>();

        if (!IsHttpUrl(options.InferenceBaseUrl))
            errors.Add("Agent.InferenceBaseUrl must be an absolute http or https URL");
        if (options.InferenceTimeoutSeconds is < 5 or > 1800)
            errors.Add($"Agent.InferenceTimeoutSeconds {options.InferenceTimeoutSeconds} must be between 5 and 1800");

        if (options.MaxModelCalls is < 1 or > 21)
            errors.Add($"Agent.MaxModelCalls {options.MaxModelCalls} must be between 1 and 21");
        if (options.RequestTimeoutSeconds is < 1 or > 1800)
            errors.Add($"Agent.RequestTimeoutSeconds {options.RequestTimeoutSeconds} must be between 1 and 1800");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < options.Models.Count; i++)
        {
            var model = options.Models[i];
            var label = string.IsNullOrWhiteSpace(model.Id) ? $"Agent.Models[{i}]" : $"Agent.Models['{model.Id}']";

            if (string.IsNullOrWhiteSpace(model.Id))
                errors.Add($"{label}: Id is required");
            else if (!ids.Add(model.Id))
                errors.Add($"{label}: duplicate model id");

            if (string.IsNullOrWhiteSpace(model.InferenceModel))
                errors.Add($"{label}: InferenceModel is required");
            if (model.MaxToolRounds is < 1 or > 20)
                errors.Add($"{label}: MaxToolRounds must be between 1 and 20");
        }

        if (options.DefaultModelId is { Length: > 0 } defaultId && !ids.Contains(defaultId) && !options.AllowUnlistedModels)
            errors.Add($"Agent.DefaultModelId '{defaultId}' is not one of Agent.Models");

        if (!string.IsNullOrWhiteSpace(options.EmbeddingBaseUrl))
        {
            if (!IsHttpUrl(options.EmbeddingBaseUrl))
                errors.Add("Agent.EmbeddingBaseUrl must be an absolute http or https URL");
            if (string.IsNullOrWhiteSpace(options.EmbeddingModel))
                errors.Add("Agent.EmbeddingModel is required when Agent.EmbeddingBaseUrl is set");
        }

        if (options.MaxToolsPerRequest is < 1 or > 64)
            errors.Add($"Agent.MaxToolsPerRequest {options.MaxToolsPerRequest} must be between 1 and 64");
        if (options.MaxToolRounds is < 1 or > 20)
            errors.Add($"Agent.MaxToolRounds {options.MaxToolRounds} must be between 1 and 20");
        if (options.MaxToolCallsPerRound is < 1 or > 32)
            errors.Add($"Agent.MaxToolCallsPerRound {options.MaxToolCallsPerRound} must be between 1 and 32");
        if (options.MaxInvalidToolCalls is < 1 or > 20)
            errors.Add($"Agent.MaxInvalidToolCalls {options.MaxInvalidToolCalls} must be between 1 and 20");
        // NaN passes both range comparisons, and a non-finite value cannot be written as JSON, which failed the first
        // tool round with an exception.
        if (options.ToolRoundTemperature is { } temperature && (!double.IsFinite(temperature) || temperature is < 0 or > 2))
            errors.Add($"Agent.ToolRoundTemperature {temperature} must be a finite number between 0 and 2");
        if (options.StreamKeepAliveInterval < MinKeepAlive || options.StreamKeepAliveInterval > MaxKeepAlive)
            errors.Add($"Agent.StreamKeepAliveInterval {options.StreamKeepAliveInterval} must be between 100 ms and 5 minutes");

        return errors;
    }

    private static bool IsHttpUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}
