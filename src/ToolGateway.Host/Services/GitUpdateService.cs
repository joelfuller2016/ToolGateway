using System.Text;
using CliWrap;
using CliWrap.Buffered;
using Microsoft.Extensions.Logging;

namespace ToolGateway.Host.Services;

/// <summary>
/// Manages git clone/pull and npm install operations for plugin repositories.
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
    /// Clones or pulls the latest changes for a plugin repository, then runs npm install.
    /// </summary>
    /// <param name="repoUrl">The git remote URL to clone from.</param>
    /// <param name="localPath">The local directory to clone into or pull within.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>An <see cref="UpdateResult"/> summarizing what happened.</returns>
    public async Task<UpdateResult> UpdatePluginRepoAsync(string repoUrl, string localPath, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repoUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);

        var output = new StringBuilder();
        var filesChanged = 0;
        var newCommits = 0;

        try
        {
            if (!Directory.Exists(localPath))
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
                // Pull latest changes.
                _logger.LogInformation("Pulling latest changes in {LocalPath}", localPath);

                // Capture the current HEAD before pull for diff stats.
                var headBefore = await Cli.Wrap("git")
                    .WithArguments(["-C", localPath, "rev-parse", "HEAD"])
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteBufferedAsync(ct);

                var beforeSha = headBefore.StandardOutput.Trim();

                var pullResult = await Cli.Wrap("git")
                    .WithArguments(["-C", localPath, "pull", "--ff-only", "origin", "main"])
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteBufferedAsync(ct);

                output.AppendLine(pullResult.StandardOutput);
                if (!string.IsNullOrWhiteSpace(pullResult.StandardError))
                    output.AppendLine(pullResult.StandardError);

                if (pullResult.ExitCode != 0)
                {
                    _logger.LogError("git pull failed with exit code {ExitCode}: {StdErr}",
                        pullResult.ExitCode, pullResult.StandardError);
                    return new UpdateResult(
                        Success: false,
                        FilesChanged: 0,
                        NewCommits: 0,
                        Output: output.ToString().Trim());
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

            // Run npm install (Windows requires cmd.exe wrapper).
            _logger.LogInformation("Running npm install in {LocalPath}", localPath);

            var npmResult = await Cli.Wrap("cmd.exe")
                .WithArguments(["/c", "npm", "install", "--production"])
                .WithWorkingDirectory(localPath)
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            output.AppendLine(npmResult.StandardOutput);
            if (!string.IsNullOrWhiteSpace(npmResult.StandardError))
                output.AppendLine(npmResult.StandardError);

            var npmSuccess = npmResult.ExitCode == 0;
            if (!npmSuccess)
            {
                _logger.LogWarning("npm install failed with exit code {ExitCode}", npmResult.ExitCode);
            }

            var finalOutput = output.ToString().Trim();
            _logger.LogInformation("Update complete: {FilesChanged} file(s) changed, {NewCommits} new commit(s), npm: {NpmStatus}",
                filesChanged, newCommits, npmSuccess ? "ok" : "FAILED");

            return new UpdateResult(
                Success: npmSuccess,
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
}

/// <summary>
/// Summarizes the outcome of a git update + npm install operation.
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
