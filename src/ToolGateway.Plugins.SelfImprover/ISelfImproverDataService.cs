using ToolGateway.Plugins.SelfImprover.Models;

namespace ToolGateway.Plugins.SelfImprover;

/// <summary>
/// Data access interface for the Self-Improver plugin. Implemented in the Host project
/// where the DbContext is available, and injected into SelfImproverService at startup.
/// </summary>
public interface ISelfImproverDataService
{
    // ── Process Logs ──────────────────────────────────────────────────────

    /// <summary>
    /// Records a process log entry for an AI operation.
    /// </summary>
    Task LogProcessAsync(
        string operation, string? appName, string? taskType,
        string? input, string? output,
        int durationMs, int tokensUsed, string? model,
        double? score, bool success, string? error, string? metadata,
        CancellationToken ct = default);

    /// <summary>
    /// Retrieves process logs filtered by operation and app name.
    /// </summary>
    Task<List<ProcessLogDto>> GetLogsAsync(
        string? operation, string? appName,
        int limit, int offset,
        CancellationToken ct = default);

    // ── Reflections ───────────────────────────────────────────────────────

    /// <summary>
    /// Saves a self-reflection entry and returns its ID.
    /// </summary>
    Task<int> SaveReflectionAsync(
        string? appName, string? taskType,
        string reflection, string? context, string outcome,
        CancellationToken ct = default);

    /// <summary>
    /// Retrieves reflections filtered by app name and task type.
    /// </summary>
    Task<List<ReflectionDto>> GetReflectionsAsync(
        string? appName, string? taskType, int limit,
        CancellationToken ct = default);

    // ── Skills ────────────────────────────────────────────────────────────

    /// <summary>
    /// Saves a reusable skill and returns its ID.
    /// </summary>
    Task<int> SaveSkillAsync(
        string? appName, string? taskType,
        string name, string? description, string promptTemplate,
        string? exampleInput, string? exampleOutput,
        CancellationToken ct = default);

    /// <summary>
    /// Retrieves skills filtered by app name and task type.
    /// </summary>
    Task<List<SkillDto>> GetSkillsAsync(
        string? appName, string? taskType, int limit,
        CancellationToken ct = default);

    /// <summary>
    /// Increments a skill's usage counter and success/fail tally.
    /// </summary>
    Task IncrementSkillUsageAsync(int skillId, bool success, CancellationToken ct = default);

    /// <summary>
    /// Deletes a skill by ID. Returns true if found and deleted.
    /// </summary>
    Task<bool> DeleteSkillAsync(int id, CancellationToken ct = default);

    // ── Prompt Versions ───────────────────────────────────────────────────

    /// <summary>
    /// Saves a prompt version and returns its ID.
    /// </summary>
    Task<int> SavePromptVersionAsync(
        string? appName, string? taskType,
        string promptText, double score,
        int? parentId, int generation,
        CancellationToken ct = default);

    /// <summary>
    /// Retrieves prompt versions filtered by app name and task type.
    /// </summary>
    Task<List<PromptVersionDto>> GetPromptVersionsAsync(
        string? appName, string? taskType, int limit,
        CancellationToken ct = default);

    /// <summary>
    /// Gets the currently active prompt for an app+task pair, or null if none is set.
    /// </summary>
    Task<PromptVersionDto?> GetActivePromptAsync(
        string appName, string taskType,
        CancellationToken ct = default);

    /// <summary>
    /// Sets a prompt version as the active prompt for its app+task pair.
    /// </summary>
    Task SetActivePromptAsync(int id, CancellationToken ct = default);

    // ── Improvement Plans ─────────────────────────────────────────────────

    /// <summary>
    /// Saves an improvement plan and returns its ID.
    /// </summary>
    Task<int> SavePlanAsync(
        string title, string? description, string category,
        string priority, string? sourceAnalysis,
        string? suggestedActionsJson, string? impact,
        CancellationToken ct = default);

    /// <summary>
    /// Retrieves improvement plans filtered by status and priority.
    /// </summary>
    Task<List<ImprovementPlanDto>> GetPlansAsync(
        string? status, string? priority, int limit,
        CancellationToken ct = default);

    /// <summary>
    /// Updates an existing improvement plan's status, priority, or description.
    /// </summary>
    Task UpdatePlanAsync(
        int id, string? status, string? priority, string? description,
        CancellationToken ct = default);

    /// <summary>
    /// Deletes an improvement plan by ID. Returns true if found and deleted.
    /// </summary>
    Task<bool> DeletePlanAsync(int id, CancellationToken ct = default);

    // ── Research ──────────────────────────────────────────────────────────

    /// <summary>
    /// Saves a research result and returns its ID.
    /// </summary>
    Task<int> SaveResearchAsync(
        string query, string source, string? summary, string? rawData,
        double relevance, DateTime? expiresAt,
        CancellationToken ct = default);

    /// <summary>
    /// Searches for cached research results matching a query.
    /// </summary>
    Task<List<ResearchResultDto>> SearchResearchAsync(
        string query, int limit,
        CancellationToken ct = default);

    /// <summary>
    /// Returns unexpired cached research whose query equals <paramref name="query"/> (ASCII letters compared without
    /// case) and whose source is one of <paramref name="sources"/>. Both filters apply before <paramref name="limit"/>.
    /// </summary>
    Task<List<ResearchResultDto>> GetCachedResearchAsync(
        string query, IReadOnlyCollection<string> sources, int limit,
        CancellationToken ct = default);

    // ── Memory ────────────────────────────────────────────────────────────

    /// <summary>
    /// Saves or updates a memory entry by category+key.
    /// </summary>
    Task SaveMemoryAsync(
        string category, string key, string value,
        double confidence, string? source,
        CancellationToken ct = default);

    /// <summary>
    /// Retrieves memory entries filtered by category and key.
    /// </summary>
    Task<List<MemoryEntryDto>> GetMemoryAsync(
        string? category, string? key, int limit,
        CancellationToken ct = default);

    /// <summary>
    /// Deletes a memory entry by ID. Returns true if found and deleted.
    /// </summary>
    Task<bool> DeleteMemoryAsync(int id, CancellationToken ct = default);

    // ── Settings ──────────────────────────────────────────────────────────

    /// <summary>
    /// Gets all plugin settings as a key-value dictionary.
    /// </summary>
    Task<Dictionary<string, string>> GetSettingsAsync(CancellationToken ct = default);

    /// <summary>
    /// Saves or updates plugin settings from a key-value dictionary.
    /// </summary>
    Task SaveSettingsAsync(Dictionary<string, string> settings, CancellationToken ct = default);

    // ── Stats ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Gets aggregate statistics for the self-improver dashboard.
    /// </summary>
    Task<SelfImproverStatsDto> GetStatsAsync(CancellationToken ct = default);
}
