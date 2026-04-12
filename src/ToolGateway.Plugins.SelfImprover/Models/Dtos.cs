namespace ToolGateway.Plugins.SelfImprover.Models;

/// <summary>
/// A single process log entry recording an AI operation's inputs, outputs, and metrics.
/// </summary>
public sealed record ProcessLogDto(
    long Id,
    DateTime Timestamp,
    string Operation,
    string? AppName,
    string? TaskType,
    string? InputSummary,
    string? OutputSummary,
    int DurationMs,
    int TokensUsed,
    string? ModelUsed,
    double? Score,
    bool Success,
    string? ErrorMessage);

/// <summary>
/// A self-reflection entry generated after a failure or learning event.
/// </summary>
public sealed record ReflectionDto(
    int Id,
    string? AppName,
    string? TaskType,
    string ReflectionText,
    string? ContextSummary,
    string Outcome,
    DateTime CreatedAt);

/// <summary>
/// A reusable skill (prompt template + examples) discovered through learning.
/// </summary>
public sealed record SkillDto(
    int Id,
    string? AppName,
    string? TaskType,
    string SkillName,
    string? Description,
    string PromptTemplate,
    string? ExampleInput,
    string? ExampleOutput,
    int SuccessCount,
    int FailCount,
    DateTime? LastUsed,
    DateTime CreatedAt);

/// <summary>
/// A versioned prompt that has been evaluated and scored for a specific app+task pair.
/// </summary>
public sealed record PromptVersionDto(
    int Id,
    string? AppName,
    string? TaskType,
    string PromptText,
    double Score,
    int EvaluationCount,
    int? ParentId,
    int Generation,
    bool IsActive,
    DateTime CreatedAt);

/// <summary>
/// An improvement plan describing a category of enhancement with priority and status.
/// </summary>
public sealed record ImprovementPlanDto(
    int Id,
    string Title,
    string? Description,
    string Category,
    string Priority,
    string Status,
    string? SourceAnalysis,
    string? SuggestedActionsJson,
    string? Impact,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? CompletedAt);

/// <summary>
/// A cached research result from a web search or knowledge query.
/// </summary>
public sealed record ResearchResultDto(
    int Id,
    string Query,
    string Source,
    string? ResultSummary,
    double Relevance,
    DateTime CreatedAt);

/// <summary>
/// A key-value memory entry with confidence scoring and access tracking.
/// </summary>
public sealed record MemoryEntryDto(
    int Id,
    string Category,
    string Key,
    string Value,
    double Confidence,
    string? Source,
    DateTime CreatedAt,
    int AccessCount);

/// <summary>
/// Aggregate statistics for the self-improver system dashboard.
/// </summary>
public sealed record SelfImproverStatsDto(
    int TotalLogs,
    int TotalReflections,
    int TotalSkills,
    int TotalPrompts,
    int TotalPlans,
    int TotalResearch,
    int TotalMemory,
    double AvgScore,
    int SuccessRate);
