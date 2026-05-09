using System.Text;
using CliWrap;
using CliWrap.Buffered;
using Microsoft.EntityFrameworkCore;
using ToolGateway.Host.Data;

namespace ToolGateway.Host.Services;

/// <summary>
/// CRUD operations and git sync for locally registered applications.
/// </summary>
public sealed class LocalAppService
{
    private readonly IDbContextFactory<ToolGatewayDbContext> _dbFactory;
    private readonly ILogger<LocalAppService> _logger;

    public LocalAppService(IDbContextFactory<ToolGatewayDbContext> dbFactory, ILogger<LocalAppService> logger)
    {
        _dbFactory = dbFactory;
        _logger = logger;
    }

    public async Task<List<LocalAppEntity>> GetAllAsync(CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();
        return await db.LocalApps.OrderBy(a => a.Name).ToListAsync(ct);
    }

    public async Task<LocalAppEntity?> GetByIdAsync(int id, CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();
        return await db.LocalApps.FindAsync([id], ct);
    }

    public async Task<LocalAppEntity> AddAsync(LocalAppEntity app, CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();
        app.AddedAt = DateTime.UtcNow;
        db.LocalApps.Add(app);
        await db.SaveChangesAsync(ct);
        _logger.LogInformation("Added local app: {Name} at {Path}", app.Name, app.LocalPath);
        return app;
    }

    public async Task AddRangeAsync(IEnumerable<LocalAppEntity> apps, CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();
        var existingPaths = (await db.LocalApps.Select(a => a.LocalPath).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var newApps = apps.Where(a => !existingPaths.Contains(a.LocalPath)).ToList();
        if (newApps.Count == 0) return;

        foreach (var app in newApps)
            app.AddedAt = DateTime.UtcNow;

        db.LocalApps.AddRange(newApps);
        await db.SaveChangesAsync(ct);
        _logger.LogInformation("Added {Count} local app(s) from scan", newApps.Count);
    }

    public async Task UpdateAsync(LocalAppEntity app, CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();
        db.LocalApps.Update(app);
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();
        var app = await db.LocalApps.FindAsync([id], ct);
        if (app is not null)
        {
            db.LocalApps.Remove(app);
            await db.SaveChangesAsync(ct);
            _logger.LogInformation("Removed local app: {Name}", app.Name);
        }
    }

    public async Task SetEnabledAsync(int id, bool enabled, CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();
        var app = await db.LocalApps.FindAsync([id], ct);
        if (app is not null)
        {
            app.IsEnabled = enabled;
            await db.SaveChangesAsync(ct);
        }
    }

    // --- Components ---

    public async Task<Dictionary<int, List<AppComponentEntity>>> GetAllComponentsGroupedAsync(CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();
        var all = await db.AppComponents.OrderBy(c => c.Order).ToListAsync(ct);
        return all.GroupBy(c => c.LocalAppId).ToDictionary(g => g.Key, g => g.ToList());
    }

    public async Task<List<AppComponentEntity>> GetComponentsAsync(int appId, CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();
        return await db.AppComponents
            .Where(c => c.LocalAppId == appId)
            .OrderBy(c => c.Order)
            .ToListAsync(ct);
    }

    public async Task<AppComponentEntity> AddComponentAsync(AppComponentEntity component, CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();
        db.AppComponents.Add(component);
        await db.SaveChangesAsync(ct);
        return component;
    }

    public async Task UpdateComponentAsync(AppComponentEntity component, CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();
        db.AppComponents.Update(component);
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteComponentAsync(int componentId, CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();
        var comp = await db.AppComponents.FindAsync([componentId], ct);
        if (comp is not null)
        {
            db.AppComponents.Remove(comp);
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task DeleteComponentsForAppAsync(int appId, CancellationToken ct = default)
    {
        await using var db = _dbFactory.CreateDbContext();
        var comps = await db.AppComponents.Where(c => c.LocalAppId == appId).ToListAsync(ct);
        db.AppComponents.RemoveRange(comps);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Git pull (fetch + ff) for a local app.
    /// </summary>
    public async Task<GitSyncResult> PullAsync(LocalAppEntity app, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(app.LocalPath) || !Directory.Exists(Path.Combine(app.LocalPath, ".git")))
            return new GitSyncResult(false, "Not a git repository");

        var output = new StringBuilder();
        try
        {
            var pullResult = await Cli.Wrap("git")
                .WithArguments(["-C", app.LocalPath, "pull", "--ff-only"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            output.AppendLine(pullResult.StandardOutput);
            if (!string.IsNullOrWhiteSpace(pullResult.StandardError))
                output.AppendLine(pullResult.StandardError);

            if (pullResult.ExitCode == 0)
            {
                await using var db = _dbFactory.CreateDbContext();
                var entity = await db.LocalApps.FindAsync([app.Id], ct);
                if (entity is not null)
                {
                    entity.LastSynced = DateTime.UtcNow;
                    await db.SaveChangesAsync(ct);
                }
            }

            return new GitSyncResult(pullResult.ExitCode == 0, output.ToString().Trim());
        }
        catch (Exception ex)
        {
            return new GitSyncResult(false, $"Error: {ex.Message}");
        }
    }

    /// <summary>
    /// Git push for a local app.
    /// </summary>
    public async Task<GitSyncResult> PushAsync(LocalAppEntity app, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(app.LocalPath) || !Directory.Exists(Path.Combine(app.LocalPath, ".git")))
            return new GitSyncResult(false, "Not a git repository");

        var output = new StringBuilder();
        try
        {
            var pushResult = await Cli.Wrap("git")
                .WithArguments(["-C", app.LocalPath, "push"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            output.AppendLine(pushResult.StandardOutput);
            if (!string.IsNullOrWhiteSpace(pushResult.StandardError))
                output.AppendLine(pushResult.StandardError);

            return new GitSyncResult(pushResult.ExitCode == 0, output.ToString().Trim());
        }
        catch (Exception ex)
        {
            return new GitSyncResult(false, $"Error: {ex.Message}");
        }
    }

    /// <summary>
    /// Gets git status summary for a local app.
    /// </summary>
    public async Task<string> GetGitStatusAsync(LocalAppEntity app, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(app.LocalPath) || !Directory.Exists(Path.Combine(app.LocalPath, ".git")))
            return "Not a git repo";

        try
        {
            var result = await Cli.Wrap("git")
                .WithArguments(["-C", app.LocalPath, "status", "--short"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            var statusText = result.StandardOutput.Trim();
            return string.IsNullOrEmpty(statusText) ? "Clean" : statusText;
        }
        catch
        {
            return "Error reading status";
        }
    }
}

public sealed record GitSyncResult(bool Success, string Output);
