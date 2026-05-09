using Microsoft.EntityFrameworkCore;
using ToolGateway.Host.Data;

namespace ToolGateway.Host.Services;

/// <summary>
/// Provides CRUD operations for general application settings stored in SQLite.
/// Uses <see cref="IDbContextFactory{TContext}"/> for safe concurrent access.
/// </summary>
public sealed class SettingsService
{
    private readonly IDbContextFactory<ToolGatewayDbContext> _dbFactory;
    private readonly ILogger<SettingsService> _logger;

    public SettingsService(IDbContextFactory<ToolGatewayDbContext> dbFactory, ILogger<SettingsService> logger)
    {
        _dbFactory = dbFactory;
        _logger = logger;
    }

    /// <summary>
    /// Gets a single setting by key.
    /// </summary>
    public async Task<AppSettingEntity?> GetAsync(string key, CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();
        return await db.AppSettings.FindAsync([key], ct);
    }

    /// <summary>
    /// Gets all settings, optionally filtered by category.
    /// </summary>
    public async Task<IReadOnlyList<AppSettingEntity>> GetAllAsync(string? category = null, CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();
        var query = db.AppSettings.AsQueryable();

        if (!string.IsNullOrWhiteSpace(category))
            query = query.Where(s => s.Category == category);

        return await query.OrderBy(s => s.Category).ThenBy(s => s.Key).ToListAsync(ct);
    }

    /// <summary>
    /// Gets distinct setting categories.
    /// </summary>
    public async Task<IReadOnlyList<string>> GetCategoriesAsync(CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();
        return await db.AppSettings
            .Select(s => s.Category)
            .Distinct()
            .OrderBy(c => c)
            .ToListAsync(ct);
    }

    /// <summary>
    /// Sets a single setting (upsert). Creates if missing, updates if exists.
    /// </summary>
    public async Task SetAsync(string key, string value, string? description = null, string category = "General", CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();
        var existing = await db.AppSettings.FindAsync([key], ct);

        if (existing is not null)
        {
            existing.Value = value;
            existing.Description = description ?? existing.Description;
            existing.Category = category;
            existing.LastModified = DateTime.UtcNow;
        }
        else
        {
            db.AppSettings.Add(new AppSettingEntity
            {
                Key = key,
                Value = value,
                Description = description,
                Category = category,
                LastModified = DateTime.UtcNow
            });
        }

        await db.SaveChangesAsync(ct);
        _logger.LogDebug("Setting '{Key}' updated in category '{Category}'", key, category);
    }

    /// <summary>
    /// Deletes a single setting by key.
    /// </summary>
    public async Task<bool> DeleteAsync(string key, CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();
        var existing = await db.AppSettings.FindAsync([key], ct);
        if (existing is null)
            return false;

        db.AppSettings.Remove(existing);
        await db.SaveChangesAsync(ct);
        _logger.LogDebug("Setting '{Key}' deleted", key);
        return true;
    }

    /// <summary>
    /// Gets all settings in a category as a key-value dictionary.
    /// </summary>
    public async Task<Dictionary<string, string>> GetCategoryAsDictAsync(string category, CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();
        return await db.AppSettings
            .Where(s => s.Category == category)
            .ToDictionaryAsync(s => s.Key, s => s.Value, ct);
    }
}
