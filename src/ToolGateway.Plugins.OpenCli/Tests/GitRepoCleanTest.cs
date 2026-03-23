using System.Diagnostics;
using CliWrap;
using CliWrap.Buffered;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.OpenCli.Tests;

/// <summary>
/// Checks that the local git repository has a clean working tree (no uncommitted changes).
/// </summary>
public sealed class GitRepoCleanTest : IPluginTest<OpenCliPlugin>
{
    private readonly OpenCliConfig _config;

    public GitRepoCleanTest(IOptions<OpenCliConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "git-repo-clean";
    public string Description => "Checks that git status in the local repository shows a clean working tree";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "opencli";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        var path = _config.LocalPath;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                "Repository directory does not exist", sw.Elapsed, null);
        }

        try
        {
            var result = await Cli.Wrap("cmd.exe")
                .WithArguments(["/c", "git status --porcelain"])
                .WithWorkingDirectory(path)
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            sw.Stop();

            if (result.ExitCode != 0)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    $"git status failed with exit code {result.ExitCode}", sw.Elapsed, null);
            }

            if (string.IsNullOrWhiteSpace(result.StandardOutput))
            {
                return new TestResult(true, TestName, PluginName, Category,
                    "Repository working tree is clean", sw.Elapsed, null);
            }

            var modifiedFiles = result.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            var modifiedCount = modifiedFiles.Length;

            // npm install in a freshly cloned repo creates package-lock.json changes.
            // This is expected after auto-install — report as informational pass.
            var allNpmArtifacts = modifiedFiles.All(f =>
                f.TrimStart().Contains("package-lock.json") ||
                f.TrimStart().Contains("node_modules"));

            if (allNpmArtifacts)
            {
                return new TestResult(true, TestName, PluginName, Category,
                    $"Repository has {modifiedCount} npm-related change(s) (expected after install)", sw.Elapsed, null);
            }

            return new TestResult(false, TestName, PluginName, Category,
                $"Repository has {modifiedCount} uncommitted changes", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Git status check failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
