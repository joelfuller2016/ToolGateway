using Microsoft.EntityFrameworkCore;
using ToolGateway.Host.Data;
using ToolGateway.Plugins.SelfImprover;
using ToolGateway.Plugins.SelfImprover.Models;

namespace ToolGateway.Host.Services;

/// <summary>
/// EF Core implementation of <see cref="ISelfImproverDataService"/>.
/// Uses IDbContextFactory to create short-lived DbContext instances per operation,
/// keeping connections open only as long as needed.
/// </summary>
public sealed class SelfImproverDataService : ISelfImproverDataService
{
    private readonly IDbContextFactory<ToolGatewayDbContext> _dbFactory;

    public SelfImproverDataService(IDbContextFactory<ToolGatewayDbContext> dbFactory)
    {
        _dbFactory = dbFactory;
    }

    // ── Process Logs ──────────────────────────────────────────────────────

    public async Task LogProcessAsync(
        string operation, string? appName, string? taskType,
        string? input, string? output,
        int durationMs, int tokensUsed, string? model,
        double? score, bool success, string? error, string? metadata,
        CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();

        db.ProcessLogs.Add(new ProcessLogEntity
        {
            Timestamp = DateTime.UtcNow,
            Operation = operation,
            AppName = appName,
            TaskType = taskType,
            InputSummary = Truncate(input, 500),
            OutputSummary = Truncate(output, 500),
            DurationMs = durationMs,
            TokensUsed = tokensUsed,
            ModelUsed = model,
            Score = score,
            Success = success,
            ErrorMessage = error,
            MetadataJson = metadata
        });

        await db.SaveChangesAsync(ct);
    }

    public async Task<List<ProcessLogDto>> GetLogsAsync(
        string? operation, string? appName,
        int limit, int offset,
        CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();

        var query = db.ProcessLogs.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(operation))
            query = query.Where(l => l.Operation == operation);

        if (!string.IsNullOrWhiteSpace(appName))
            query = query.Where(l => l.AppName == appName);

        return await query
            .OrderByDescending(l => l.Timestamp)
            .Skip(offset)
            .Take(limit)
            .Select(l => new ProcessLogDto(
                l.Id,
                l.Timestamp,
                l.Operation,
                l.AppName,
                l.TaskType,
                l.InputSummary,
                l.OutputSummary,
                l.DurationMs,
                l.TokensUsed,
                l.ModelUsed,
                l.Score,
                l.Success,
                l.ErrorMessage))
            .ToListAsync(ct);
    }

    // ── Reflections ───────────────────────────────────────────────────────

    public async Task<int> SaveReflectionAsync(
        string? appName, string? taskType,
        string reflection, string? context, string outcome,
        CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();

        var entity = new ReflectionEntity
        {
            AppName = appName,
            TaskType = taskType,
            ReflectionText = reflection,
            ContextSummary = context,
            Outcome = outcome,
            CreatedAt = DateTime.UtcNow
        };

        db.Reflections.Add(entity);
        await db.SaveChangesAsync(ct);
        return entity.Id;
    }

    public async Task<List<ReflectionDto>> GetReflectionsAsync(
        string? appName, string? taskType, int limit,
        CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();

        var query = db.Reflections.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(appName))
            query = query.Where(r => r.AppName == appName);

        if (!string.IsNullOrWhiteSpace(taskType))
            query = query.Where(r => r.TaskType == taskType);

        return await query
            .OrderByDescending(r => r.CreatedAt)
            .Take(limit)
            .Select(r => new ReflectionDto(
                r.Id,
                r.AppName,
                r.TaskType,
                r.ReflectionText,
                r.ContextSummary,
                r.Outcome,
                r.CreatedAt))
            .ToListAsync(ct);
    }

    // ── Skills ────────────────────────────────────────────────────────────

    public async Task<int> SaveSkillAsync(
        string? appName, string? taskType,
        string name, string? description, string promptTemplate,
        string? exampleInput, string? exampleOutput,
        CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();

        var entity = new SkillEntity
        {
            AppName = appName,
            TaskType = taskType,
            SkillName = name,
            Description = description,
            PromptTemplate = promptTemplate,
            ExampleInput = exampleInput,
            ExampleOutput = exampleOutput,
            SuccessCount = 0,
            FailCount = 0,
            CreatedAt = DateTime.UtcNow
        };

        db.Skills.Add(entity);
        await db.SaveChangesAsync(ct);
        return entity.Id;
    }

    public async Task<List<SkillDto>> GetSkillsAsync(
        string? appName, string? taskType, int limit,
        CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();

        var query = db.Skills.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(appName))
            query = query.Where(s => s.AppName == appName);

        if (!string.IsNullOrWhiteSpace(taskType))
            query = query.Where(s => s.TaskType == taskType);

        return await query
            .OrderByDescending(s => s.CreatedAt)
            .Take(limit)
            .Select(s => new SkillDto(
                s.Id,
                s.AppName,
                s.TaskType,
                s.SkillName,
                s.Description,
                s.PromptTemplate,
                s.ExampleInput,
                s.ExampleOutput,
                s.SuccessCount,
                s.FailCount,
                s.LastUsed,
                s.CreatedAt))
            .ToListAsync(ct);
    }

    public async Task IncrementSkillUsageAsync(int skillId, bool success, CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();

        var skill = await db.Skills.FindAsync([skillId], ct);
        if (skill is null) return;

        if (success)
            skill.SuccessCount++;
        else
            skill.FailCount++;

        skill.LastUsed = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    // ── Prompt Versions ───────────────────────────────────────────────────

    public async Task<int> SavePromptVersionAsync(
        string? appName, string? taskType,
        string promptText, double score,
        int? parentId, int generation,
        CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();

        var entity = new PromptVersionEntity
        {
            AppName = appName,
            TaskType = taskType,
            PromptText = promptText,
            Score = score,
            EvaluationCount = 1,
            ParentId = parentId,
            Generation = generation,
            IsActive = false,
            CreatedAt = DateTime.UtcNow
        };

        db.PromptVersions.Add(entity);
        await db.SaveChangesAsync(ct);
        return entity.Id;
    }

    public async Task<List<PromptVersionDto>> GetPromptVersionsAsync(
        string? appName, string? taskType, int limit,
        CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();

        var query = db.PromptVersions.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(appName))
            query = query.Where(p => p.AppName == appName);

        if (!string.IsNullOrWhiteSpace(taskType))
            query = query.Where(p => p.TaskType == taskType);

        return await query
            .OrderByDescending(p => p.Score)
            .Take(limit)
            .Select(p => new PromptVersionDto(
                p.Id,
                p.AppName,
                p.TaskType,
                p.PromptText,
                p.Score,
                p.EvaluationCount,
                p.ParentId,
                p.Generation,
                p.IsActive,
                p.CreatedAt))
            .ToListAsync(ct);
    }

    public async Task<PromptVersionDto?> GetActivePromptAsync(
        string appName, string taskType,
        CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();

        var p = await db.PromptVersions
            .AsNoTracking()
            .Where(p => p.AppName == appName && p.TaskType == taskType && p.IsActive)
            .FirstOrDefaultAsync(ct);

        if (p is null) return null;

        return new PromptVersionDto(
            p.Id, p.AppName, p.TaskType, p.PromptText,
            p.Score, p.EvaluationCount, p.ParentId,
            p.Generation, p.IsActive, p.CreatedAt);
    }

    public async Task SetActivePromptAsync(int id, CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();

        var target = await db.PromptVersions.FindAsync([id], ct);
        if (target is null) return;

        // Deactivate all other prompts for the same app+task pair
        var siblings = await db.PromptVersions
            .Where(p => p.AppName == target.AppName
                     && p.TaskType == target.TaskType
                     && p.IsActive
                     && p.Id != id)
            .ToListAsync(ct);

        foreach (var sibling in siblings)
            sibling.IsActive = false;

        target.IsActive = true;
        await db.SaveChangesAsync(ct);
    }

    // ── Improvement Plans ─────────────────────────────────────────────────

    public async Task<int> SavePlanAsync(
        string title, string? description, string category,
        string priority, string? sourceAnalysis,
        string? suggestedActionsJson, string? impact,
        CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();

        var now = DateTime.UtcNow;
        var entity = new ImprovementPlanEntity
        {
            Title = title,
            Description = description,
            Category = category,
            Priority = priority,
            Status = "proposed",
            SourceAnalysis = sourceAnalysis,
            SuggestedActionsJson = suggestedActionsJson,
            Impact = impact,
            CreatedAt = now,
            UpdatedAt = now
        };

        db.ImprovementPlans.Add(entity);
        await db.SaveChangesAsync(ct);
        return entity.Id;
    }

    public async Task<List<ImprovementPlanDto>> GetPlansAsync(
        string? status, string? priority, int limit,
        CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();

        var query = db.ImprovementPlans.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(p => p.Status == status);

        if (!string.IsNullOrWhiteSpace(priority))
            query = query.Where(p => p.Priority == priority);

        return await query
            .OrderByDescending(p => p.UpdatedAt)
            .Take(limit)
            .Select(p => new ImprovementPlanDto(
                p.Id,
                p.Title,
                p.Description,
                p.Category,
                p.Priority,
                p.Status,
                p.SourceAnalysis,
                p.SuggestedActionsJson,
                p.Impact,
                p.CreatedAt,
                p.UpdatedAt,
                p.CompletedAt))
            .ToListAsync(ct);
    }

    public async Task UpdatePlanAsync(
        int id, string? status, string? priority, string? description,
        CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();

        var plan = await db.ImprovementPlans.FindAsync([id], ct);
        if (plan is null) return;

        if (status is not null)
        {
            plan.Status = status;
            if (status == "completed")
                plan.CompletedAt = DateTime.UtcNow;
        }

        if (priority is not null)
            plan.Priority = priority;

        if (description is not null)
            plan.Description = description;

        plan.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    // ── Research ──────────────────────────────────────────────────────────

    public async Task<int> SaveResearchAsync(
        string query, string source, string? summary, string? rawData,
        double relevance, DateTime? expiresAt,
        CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();

        var entity = new ResearchResultEntity
        {
            Query = query,
            Source = source,
            ResultSummary = summary,
            RawDataJson = rawData,
            Relevance = relevance,
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = expiresAt
        };

        db.ResearchResults.Add(entity);
        await db.SaveChangesAsync(ct);
        return entity.Id;
    }

    public async Task<List<ResearchResultDto>> SearchResearchAsync(
        string query, int limit,
        CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();

        // Search by substring match on the query column, ordered by relevance
        var normalizedQuery = query.ToLowerInvariant();

        return await db.ResearchResults
            .AsNoTracking()
            .Where(r => r.Query.ToLower().Contains(normalizedQuery)
                     && (r.ExpiresAt == null || r.ExpiresAt > DateTime.UtcNow))
            .OrderByDescending(r => r.Relevance)
            .ThenByDescending(r => r.CreatedAt)
            .Take(limit)
            .Select(r => new ResearchResultDto(
                r.Id,
                r.Query,
                r.Source,
                r.ResultSummary,
                r.Relevance,
                r.CreatedAt))
            .ToListAsync(ct);
    }

    public async Task<List<ResearchResultDto>> GetCachedResearchAsync(
        string query, IReadOnlyCollection<string> sources, int limit,
        CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();

        // The exact-query and source filters run in the database before Take, so newer entries whose queries only
        // contain this text cannot push a valid exact entry past the limit. SQLite's lower() folds ASCII letters.
        var normalizedQuery = query.ToLowerInvariant();
        var allowedSources = sources.ToList();

        return await db.ResearchResults
            .AsNoTracking()
            .Where(r => (r.Query == query || r.Query.ToLower() == normalizedQuery)
                     && allowedSources.Contains(r.Source)
                     && (r.ExpiresAt == null || r.ExpiresAt > DateTime.UtcNow))
            .OrderByDescending(r => r.Relevance)
            .ThenByDescending(r => r.CreatedAt)
            .Take(limit)
            .Select(r => new ResearchResultDto(
                r.Id,
                r.Query,
                r.Source,
                r.ResultSummary,
                r.Relevance,
                r.CreatedAt))
            .ToListAsync(ct);
    }

    // ── Memory ────────────────────────────────────────────────────────────

    public async Task SaveMemoryAsync(
        string category, string key, string value,
        double confidence, string? source,
        CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();

        // Upsert: find existing entry by category+key, update or insert
        var existing = await db.MemoryEntries
            .FirstOrDefaultAsync(m => m.Category == category && m.Key == key, ct);

        if (existing is not null)
        {
            existing.Value = value;
            existing.Confidence = confidence;
            existing.Source = source;
            existing.LastAccessed = DateTime.UtcNow;
            existing.AccessCount++;
        }
        else
        {
            db.MemoryEntries.Add(new MemoryEntryEntity
            {
                Category = category,
                Key = key,
                Value = value,
                Confidence = confidence,
                Source = source,
                CreatedAt = DateTime.UtcNow,
                LastAccessed = DateTime.UtcNow,
                AccessCount = 0
            });
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<List<MemoryEntryDto>> GetMemoryAsync(
        string? category, string? key, int limit,
        CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();

        var query = db.MemoryEntries.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(category))
            query = query.Where(m => m.Category == category);

        if (!string.IsNullOrWhiteSpace(key))
            query = query.Where(m => m.Key.ToLower().Contains(key.ToLowerInvariant()));

        return await query
            .OrderByDescending(m => m.LastAccessed)
            .Take(limit)
            .Select(m => new MemoryEntryDto(
                m.Id,
                m.Category,
                m.Key,
                m.Value,
                m.Confidence,
                m.Source,
                m.CreatedAt,
                m.AccessCount))
            .ToListAsync(ct);
    }

    // ── Settings ──────────────────────────────────────────────────────────

    public async Task<Dictionary<string, string>> GetSettingsAsync(CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();

        return await db.AppSettings
            .AsNoTracking()
            .Where(s => s.Category == "SelfImprover")
            .ToDictionaryAsync(s => s.Key, s => s.Value, ct);
    }

    public async Task SaveSettingsAsync(Dictionary<string, string> settings, CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();

        foreach (var (key, value) in settings)
        {
            var existing = await db.AppSettings.FindAsync([key], ct);

            if (existing is not null)
            {
                existing.Value = value;
                existing.Category = "SelfImprover";
                existing.LastModified = DateTime.UtcNow;
            }
            else
            {
                db.AppSettings.Add(new AppSettingEntity
                {
                    Key = key,
                    Value = value,
                    Category = "SelfImprover",
                    LastModified = DateTime.UtcNow
                });
            }
        }

        await db.SaveChangesAsync(ct);
    }

    // ── Stats ─────────────────────────────────────────────────────────────

    public async Task<SelfImproverStatsDto> GetStatsAsync(CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();

        var totalLogs = await db.ProcessLogs.CountAsync(ct);
        var totalReflections = await db.Reflections.CountAsync(ct);
        var totalSkills = await db.Skills.CountAsync(ct);
        var totalPrompts = await db.PromptVersions.CountAsync(ct);
        var totalPlans = await db.ImprovementPlans.CountAsync(ct);
        var totalResearch = await db.ResearchResults.CountAsync(ct);
        var totalMemory = await db.MemoryEntries.CountAsync(ct);

        var avgScore = totalLogs > 0
            ? await db.ProcessLogs
                .Where(l => l.Score != null)
                .AverageAsync(l => l.Score ?? 0.0, ct)
            : 0.0;

        var successRate = totalLogs > 0
            ? (int)Math.Round(
                100.0 * await db.ProcessLogs.CountAsync(l => l.Success, ct) / totalLogs)
            : 0;

        return new SelfImproverStatsDto(
            totalLogs,
            totalReflections,
            totalSkills,
            totalPrompts,
            totalPlans,
            totalResearch,
            totalMemory,
            Math.Round(avgScore, 2),
            successRate);
    }

    // ── Deletes ─────────────────────────────────────────────────────────

    public async Task<bool> DeleteSkillAsync(int id, CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();
        var entity = await db.Skills.FindAsync(new object[] { id }, ct);
        if (entity is null) return false;
        db.Skills.Remove(entity);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> DeletePlanAsync(int id, CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();
        var entity = await db.ImprovementPlans.FindAsync(new object[] { id }, ct);
        if (entity is null) return false;
        db.ImprovementPlans.Remove(entity);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> DeleteMemoryAsync(int id, CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();
        var entity = await db.MemoryEntries.FindAsync(new object[] { id }, ct);
        if (entity is null) return false;
        db.MemoryEntries.Remove(entity);
        await db.SaveChangesAsync(ct);
        return true;
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    private static string? Truncate(string? value, int maxLength) =>
        value is not null && value.Length > maxLength
            ? value[..maxLength]
            : value;
}
