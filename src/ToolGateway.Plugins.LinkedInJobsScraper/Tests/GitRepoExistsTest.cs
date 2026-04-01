using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.LinkedInJobsScraper.Tests;

/// <summary>
/// Checks whether the local LinkedIn Jobs Scraper repository directory exists with a .git directory.
/// </summary>
public sealed class GitRepoExistsTest : IPluginTest<LinkedInJobsScraperPlugin>
{
    private readonly LinkedInJobsScraperConfig _config;

    public GitRepoExistsTest(IOptions<LinkedInJobsScraperConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "git-repo-exists";
    public string Description => "Checks that the configured local repository path exists on disk with a .git directory";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "linkedin-jobs-scraper";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        var path = _config.LocalPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            sw.Stop();
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                "LocalPath is not configured", sw.Elapsed, null));
        }

        var exists = Directory.Exists(path);
        var gitExists = Directory.Exists(Path.Combine(path, ".git"));
        sw.Stop();

        if (exists && gitExists)
        {
            return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
                $"Repository exists at {path} with .git directory", sw.Elapsed, null));
        }

        if (exists)
        {
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                $"Directory exists at {path} but is not a git repository", sw.Elapsed, null));
        }

        return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
            $"Repository directory not found: {path}. Clone it with: git clone {_config.RepositoryUrl} \"{path}\"",
            sw.Elapsed, null));
    }
}
