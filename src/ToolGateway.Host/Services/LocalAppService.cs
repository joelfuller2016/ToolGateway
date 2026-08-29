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
    /// Fetch origin and fast-forward the app's default branch (master/main) to origin.
    /// Works regardless of which branch is currently checked out:
    ///  - If you are ON the default branch, merges origin/&lt;default&gt; with --ff-only.
    ///  - If you are on a feature branch, fast-forwards the local default branch without checking it out
    ///    (via `git fetch origin &lt;branch&gt;:&lt;branch&gt;`). Your working tree stays on the feature branch.
    /// If the local default branch has diverged from origin (non-ff), this is reported as a soft note
    /// rather than a hard failure — the user can resolve manually.
    /// </summary>
    public async Task<GitSyncResult> PullAsync(LocalAppEntity app, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(app.LocalPath) || !Directory.Exists(Path.Combine(app.LocalPath, ".git")))
            return new GitSyncResult(false, "Not a git repository");

        var output = new StringBuilder();
        try
        {
            // Step 1: Detect default branch from origin/HEAD (fallback to main → master).
            var defaultBranch = await DetectDefaultBranchAsync(app.LocalPath, ct);
            output.AppendLine($"Default branch: {defaultBranch}");

            // Step 2: Fetch origin (all refs + prune).
            var fetchResult = await Cli.Wrap("git")
                .WithArguments(["-C", app.LocalPath, "fetch", "origin", "--prune"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);
            if (!string.IsNullOrWhiteSpace(fetchResult.StandardOutput)) output.AppendLine(fetchResult.StandardOutput);
            if (!string.IsNullOrWhiteSpace(fetchResult.StandardError)) output.AppendLine(fetchResult.StandardError);
            if (fetchResult.ExitCode != 0)
                return new GitSyncResult(false, output.ToString().Trim());

            // Step 3: Figure out which branch is currently checked out.
            var curBranchResult = await Cli.Wrap("git")
                .WithArguments(["-C", app.LocalPath, "rev-parse", "--abbrev-ref", "HEAD"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);
            var currentBranch = curBranchResult.StandardOutput.Trim();

            // Step 4: Fast-forward the default branch to origin.
            if (string.Equals(currentBranch, defaultBranch, StringComparison.Ordinal))
            {
                // On the default branch — plain ff-only merge.
                var mergeResult = await Cli.Wrap("git")
                    .WithArguments(["-C", app.LocalPath, "merge", "--ff-only", $"origin/{defaultBranch}"])
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteBufferedAsync(ct);
                if (!string.IsNullOrWhiteSpace(mergeResult.StandardOutput)) output.AppendLine(mergeResult.StandardOutput);
                if (!string.IsNullOrWhiteSpace(mergeResult.StandardError)) output.AppendLine(mergeResult.StandardError);
                if (mergeResult.ExitCode != 0)
                    return new GitSyncResult(false, output.ToString().Trim());
            }
            else
            {
                // On a feature branch — ff-update the default branch without checking it out.
                // `git fetch origin master:master` only succeeds if it's a fast-forward.
                var ffResult = await Cli.Wrap("git")
                    .WithArguments(["-C", app.LocalPath, "fetch", "origin", $"{defaultBranch}:{defaultBranch}"])
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteBufferedAsync(ct);
                if (!string.IsNullOrWhiteSpace(ffResult.StandardOutput)) output.AppendLine(ffResult.StandardOutput);
                if (!string.IsNullOrWhiteSpace(ffResult.StandardError)) output.AppendLine(ffResult.StandardError);
                if (ffResult.ExitCode != 0)
                {
                    output.AppendLine($"[note] Could not fast-forward local '{defaultBranch}' — branch has diverged from origin. Resolve manually (checkout {defaultBranch} and merge/rebase).");
                }
                output.AppendLine($"[info] Working tree stays on '{currentBranch}'. Local '{defaultBranch}' is now current with origin (if ff succeeded).");
            }

            // Step 5: Update LastSynced timestamp.
            await using var db = _dbFactory.CreateDbContext();
            var entity = await db.LocalApps.FindAsync([app.Id], ct);
            if (entity is not null)
            {
                entity.LastSynced = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
            }

            return new GitSyncResult(true, output.ToString().Trim());
        }
        catch (Exception ex)
        {
            return new GitSyncResult(false, $"Error: {ex.Message}");
        }
    }

    /// <summary>
    /// Detects the default branch of a git repository. Tries origin/HEAD first,
    /// then probes for "main", then falls back to "master".
    /// </summary>
    private static async Task<string> DetectDefaultBranchAsync(string localPath, CancellationToken ct)
    {
        // 1. origin/HEAD (set when the repo was cloned)
        var symRef = await Cli.Wrap("git")
            .WithArguments(["-C", localPath, "symbolic-ref", "refs/remotes/origin/HEAD"])
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync(ct);
        if (symRef.ExitCode == 0)
        {
            var branch = symRef.StandardOutput.Trim().Replace("refs/remotes/origin/", "");
            if (!string.IsNullOrWhiteSpace(branch))
                return branch;
        }

        // 2. "main" exists remotely?
        var mainCheck = await Cli.Wrap("git")
            .WithArguments(["-C", localPath, "ls-remote", "--heads", "origin", "main"])
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync(ct);
        if (mainCheck.ExitCode == 0 && !string.IsNullOrWhiteSpace(mainCheck.StandardOutput))
            return "main";

        // 3. Fall back to "master".
        return "master";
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
