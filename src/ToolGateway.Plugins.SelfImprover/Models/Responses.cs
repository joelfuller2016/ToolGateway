namespace ToolGateway.Plugins.SelfImprover.Models;

/// <summary>
/// Result of the self-refine loop, containing the best output and iteration metadata.
/// </summary>
public sealed record RefineResponse(
    string Output,
    double Score,
    int Iterations,
    string? FinalCritique,
    List<RefineIteration> History);

/// <summary>
/// A single iteration within the refine loop showing output, critique, and score progression.
/// </summary>
public sealed record RefineIteration(
    int Iteration,
    string Output,
    string? Critique,
    double Score);

/// <summary>
/// Result of an evaluation scoring an output against criteria.
/// </summary>
public sealed record EvaluateResponse(double Score, string Explanation, string? Strengths, string? Weaknesses);

/// <summary>
/// Result of a reflection analysis on a failure.
/// </summary>
public sealed record ReflectResponse(int ReflectionId, string Reflection, string? SuggestedFix, string? RootCause);

/// <summary>
/// Result of a learn operation, indicating what was stored.
/// </summary>
public sealed record LearnResponse(bool Stored, string Summary, int? SkillId, int? ReflectionId);

/// <summary>
/// Recalled context for a task, combining reflections, skills, and active prompt.
/// </summary>
public sealed record RecallResponse(
    List<ReflectionDto> Reflections,
    List<SkillDto> Skills,
    PromptVersionDto? ActivePrompt,
    string ContextSummary);

/// <summary>
/// Result of a research query with cached results.
/// </summary>
public sealed record ResearchResponse(string Query, string Summary, List<ResearchResultDto> Results, bool FromCache)
{
    public string Mode { get; init; } = "model_summary";
    public string RetrievalStatus { get; init; } = "not_requested";
    public string SummaryKind { get; init; } = "model_generated";
    public IReadOnlyList<ResearchCitation> Sources { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public sealed record ResearchCitation(string Id, string Url, DateTimeOffset RetrievedAt, string Excerpt);

/// <summary>
/// Result of a chat completion.
/// </summary>
public sealed record ChatResponse(string Content, string? Model, int TokensUsed);

/// <summary>
/// Result of prompt evolution, showing the best prompt and evaluation details.
/// </summary>
public sealed record EvolvePromptResponse(
    int PromptVersionId,
    string BestPrompt,
    double BestScore,
    int Generation,
    List<PromptCandidate> Candidates);

/// <summary>
/// A candidate prompt generated during evolution with its evaluation score.
/// </summary>
public sealed record PromptCandidate(string PromptText, double Score, string? Rationale);

/// <summary>
/// Result of an autonomous self-improvement cycle.
/// </summary>
public sealed record AutoImproveResponse(
    int CyclesRun,
    List<AutoImproveCycle> Cycles,
    string Summary);

/// <summary>
/// A single cycle within the autonomous improvement loop.
/// </summary>
public sealed record AutoImproveCycle(
    int Cycle,
    string Phase,
    string Analysis,
    List<string> PlansCreated,
    List<string> ActionsExecuted,
    string Outcome);
