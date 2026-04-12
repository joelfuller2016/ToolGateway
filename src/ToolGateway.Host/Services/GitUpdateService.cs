using System.Text;
using CliWrap;
using CliWrap.Buffered;
using Microsoft.Extensions.Logging;

namespace ToolGateway.Host.Services;

/// <summary>
/// Manages git clone/pull and optional post-install commands for plugin repositories.
/// Uses <see href="https://github.com/Tyrrrz/CliWrap">CliWrap</see> for process execution.
/// </summary>
public sealed class GitUpdateService
{
    private readonly ILogger<GitUpdateService> _logger;

    public GitUpdateService(ILogger<GitUpdateService> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Clones or pulls the latest changes for a plugin repository, then optionally runs a post-install command.
    /// </summary>
    /// <param name="repoUrl">The git remote URL to clone from.</param>
    /// <param name="localPath">The local directory to clone into or pull within.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <param name="postInstallCommand">Optional command to run after git operations (e.g. "npm install --production"). Null to skip.</param>
    /// <returns>An <see cref="UpdateResult"/> summarizing what happened.</returns>
    public async Task<UpdateResult> UpdatePluginRepoAsync(
        string repoUrl, string localPath, CancellationToken ct, string? postInstallCommand = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repoUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);

        var output = new StringBuilder();
        var filesChanged = 0;
        var newCommits = 0;

        try
        {
            if (!Directory.Exists(localPath) || !Directory.Exists(Path.Combine(localPath, ".git")))
            {
                // Clone the repository.
                _logger.LogInformation("Cloning {RepoUrl} into {LocalPath}", repoUrl, localPath);

                var cloneResult = await Cli.Wrap("git")
                    .WithArguments(["clone", repoUrl, localPath])
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteBufferedAsync(ct);

                output.AppendLine(cloneResult.StandardOutput);
                if (!string.IsNullOrWhiteSpace(cloneResult.StandardError))
                    output.AppendLine(cloneResult.StandardError);

                if (cloneResult.ExitCode != 0)
                {
                    _logger.LogError("git clone failed with exit code {ExitCode}: {StdErr}",
                        cloneResult.ExitCode, cloneResult.StandardError);
                    return new UpdateResult(
                        Success: false,
                        FilesChanged: 0,
                        NewCommits: 0,
                        Output: output.ToString().Trim());
                }

                newCommits = -1; // Indicates fresh clone; commit count unknown.
            }
            else
            {
                // Detect the default remote branch instead of hardcoding "main".
                var defaultBranch = await DetectDefaultBranchAsync(localPath, ct);
                _logger.LogInformation("Pulling latest changes in {LocalPath} (branch: {Branch})", localPath, defaultBranch);

                // Capture the current HEAD before pull for diff stats.
                var headBefore = await Cli.Wrap("git")
                    .WithArguments(["-C", localPath, "rev-parse", "HEAD"])
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteBufferedAsync(ct);

                var beforeSha = headBefore.StandardOutput.Trim();

                // Reset any local changes that would block the pull.
                await Cli.Wrap("git")
                    .WithArguments(["-C", localPath, "checkout", "--", "."])
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteBufferedAsync(ct);

                var pullResult = await Cli.Wrap("git")
                    .WithArguments(["-C", localPath, "pull", "--ff-only", "origin", defaultBranch])
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteBufferedAsync(ct);

                output.AppendLine(pullResult.StandardOutput);
                if (!string.IsNullOrWhiteSpace(pullResult.StandardError))
                    output.AppendLine(pullResult.StandardError);

                if (pullResult.ExitCode != 0)
                {
                    // If ff-only fails, force-sync to upstream (handles diverged branches, merge conflicts, etc.).
                    _logger.LogWarning("Fast-forward pull failed for {LocalPath}, force-syncing to origin/{Branch}", localPath, defaultBranch);

                    // Abort any in-progress merge that would block reset.
                    await Cli.Wrap("git")
                        .WithArguments(["-C", localPath, "merge", "--abort"])
                        .WithValidation(CommandResultValidation.None)
                        .ExecuteBufferedAsync(ct);

                    // Fetch latest from remote.
                    var fetchResult = await Cli.Wrap("git")
                        .WithArguments(["-C", localPath, "fetch", "origin", defaultBranch])
                        .WithValidation(CommandResultValidation.None)
                        .ExecuteBufferedAsync(ct);

                    output.AppendLine(fetchResult.StandardOutput);
                    if (!string.IsNullOrWhiteSpace(fetchResult.StandardError))
                        output.AppendLine(fetchResult.StandardError);

                    // Hard-reset to upstream — these are third-party repos, local changes are disposable.
                    var resetResult = await Cli.Wrap("git")
                        .WithArguments(["-C", localPath, "reset", "--hard", $"origin/{defaultBranch}"])
                        .WithValidation(CommandResultValidation.None)
                        .ExecuteBufferedAsync(ct);

                    output.AppendLine(resetResult.StandardOutput);
                    if (!string.IsNullOrWhiteSpace(resetResult.StandardError))
                        output.AppendLine(resetResult.StandardError);

                    if (resetResult.ExitCode != 0)
                    {
                        _logger.LogError("git reset --hard failed with exit code {ExitCode}: {StdErr}",
                            resetResult.ExitCode, resetResult.StandardError);
                        return new UpdateResult(
                            Success: false,
                            FilesChanged: 0,
                            NewCommits: 0,
                            Output: output.ToString().Trim());
                    }

                    _logger.LogInformation("Force-synced {LocalPath} to origin/{Branch}", localPath, defaultBranch);
                }

                // Get new HEAD.
                var headAfter = await Cli.Wrap("git")
                    .WithArguments(["-C", localPath, "rev-parse", "HEAD"])
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteBufferedAsync(ct);

                var afterSha = headAfter.StandardOutput.Trim();

                if (!string.Equals(beforeSha, afterSha, StringComparison.OrdinalIgnoreCase))
                {
                    // Count new commits.
                    var logResult = await Cli.Wrap("git")
                        .WithArguments(["-C", localPath, "rev-list", "--count", $"{beforeSha}..{afterSha}"])
                        .WithValidation(CommandResultValidation.None)
                        .ExecuteBufferedAsync(ct);

                    if (int.TryParse(logResult.StandardOutput.Trim(), out var count))
                        newCommits = count;

                    // Count changed files.
                    var diffResult = await Cli.Wrap("git")
                        .WithArguments(["-C", localPath, "diff", "--name-only", beforeSha, afterSha])
                        .WithValidation(CommandResultValidation.None)
                        .ExecuteBufferedAsync(ct);

                    filesChanged = diffResult.StandardOutput
                        .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                        .Length;
                }
            }

            // Run optional post-install command.
            var postInstallSuccess = true;
            if (!string.IsNullOrWhiteSpace(postInstallCommand))
            {
                _logger.LogInformation("Running post-install: {Command} in {LocalPath}", postInstallCommand, localPath);

                var cmdResult = await Cli.Wrap("cmd.exe")
                    .WithArguments(["/c", .. postInstallCommand.Split(' ')])
                    .WithWorkingDirectory(localPath)
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteBufferedAsync(ct);

                output.AppendLine(cmdResult.StandardOutput);
                if (!string.IsNullOrWhiteSpace(cmdResult.StandardError))
                    output.AppendLine(cmdResult.StandardError);

                postInstallSuccess = cmdResult.ExitCode == 0;
                if (!postInstallSuccess)
                {
                    _logger.LogWarning("Post-install command failed with exit code {ExitCode}", cmdResult.ExitCode);
                }
            }

            var finalOutput = output.ToString().Trim();
            _logger.LogInformation("Update complete for {LocalPath}: {FilesChanged} file(s) changed, {NewCommits} new commit(s)",
                localPath, filesChanged, newCommits);

            return new UpdateResult(
                Success: postInstallSuccess,
                FilesChanged: filesChanged,
                NewCommits: newCommits,
                Output: finalOutput);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _logger.LogWarning("Plugin repo update was cancelled for {LocalPath}", localPath);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error updating plugin repo at {LocalPath}", localPath);
            return new UpdateResult(
                Success: false,
                FilesChanged: 0,
                NewCommits: 0,
                Output: $"Error: {ex.Message}");
        }
    }

    /// <summary>
    /// Updates all registered plugins that have a RepositoryUrl and LocalPath configured.
    /// Returns a summary of each update.
    /// </summary>
    public async Task<Dictionary<string, UpdateResult>> UpdateAllPluginsAsync(
        IEnumerable<(string Name, string RepoUrl, string LocalPath, string? PostInstallCommand)> plugins,
        CancellationToken ct)
    {
        var results = new Dictionary<string, UpdateResult>();

        foreach (var (name, repoUrl, localPath, postInstall) in plugins)
        {
            _logger.LogInformation("Auto-updating plugin repo: {PluginName}", name);
            try
            {
                var result = await UpdatePluginRepoAsync(repoUrl, localPath, ct, postInstall);
                results[name] = result;
                _logger.LogInformation("Plugin {PluginName} update: {Status} ({Files} files, {Commits} commits)",
                    name, result.Success ? "OK" : "FAILED", result.FilesChanged, result.NewCommits);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to update plugin {PluginName}", name);
                results[name] = new UpdateResult(false, 0, 0, $"Error: {ex.Message}");
            }
        }

        return results;
    }

    /// <summary>
    /// Detects the default branch of a git repository by checking origin/HEAD.
    /// Falls back to "main", then "master" if origin/HEAD is not set.
    /// </summary>
    private async Task<string> DetectDefaultBranchAsync(string localPath, CancellationToken ct)
    {
        // Try origin/HEAD (set by clone).
        var result = await Cli.Wrap("git")
            .WithArguments(["-C", localPath, "symbolic-ref", "refs/remotes/origin/HEAD"])
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync(ct);

        if (result.ExitCode == 0)
        {
            var refLine = result.StandardOutput.Trim();
            // "refs/remotes/origin/main" → "main"
            var branch = refLine.Replace("refs/remotes/origin/", "");
            if (!string.IsNullOrWhiteSpace(branch))
                return branch;
        }

        // Fallback: check if "main" exists remotely.
        var mainCheck = await Cli.Wrap("git")
            .WithArguments(["-C", localPath, "ls-remote", "--heads", "origin", "main"])
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync(ct);

        if (mainCheck.ExitCode == 0 && !string.IsNullOrWhiteSpace(mainCheck.StandardOutput))
            return "main";

        // Last resort: "master".
        return "master";
    }
}

/// <summary>
/// Summarizes the outcome of a git update + optional post-install operation.
/// </summary>
/// <param name="Success">Whether the overall operation completed without errors.</param>
/// <param name="FilesChanged">Number of files changed by the pull (-1 if fresh clone).</param>
/// <param name="NewCommits">Number of new commits pulled (-1 if fresh clone).</param>
/// <param name="Output">Combined stdout/stderr from all processes.</param>
public sealed record UpdateResult(
    bool Success,
    int FilesChanged,
    int NewCommits,
    string Output);
