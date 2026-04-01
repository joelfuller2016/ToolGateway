using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.LinkedInJobsScraper.Tests;

/// <summary>
/// Checks that the local repository contains setup.py or pyproject.toml as the Python package descriptor.
/// </summary>
public sealed class SetupFileTest : IPluginTest<LinkedInJobsScraperPlugin>
{
    private readonly LinkedInJobsScraperConfig _config;

    public SetupFileTest(IOptions<LinkedInJobsScraperConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "setup-file";
    public string Description => "Checks that setup.py or pyproject.toml exists in the local repository";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "linkedin-jobs-scraper";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var localPath = _config.LocalPath ?? "";

        if (!Directory.Exists(localPath))
        {
            sw.Stop();
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                $"Repository directory not found: {localPath}. Clone it with: git clone {_config.RepositoryUrl} \"{localPath}\"",
                sw.Elapsed, null));
        }

        var hasSetupPy = File.Exists(Path.Combine(localPath, "setup.py"));
        var hasPyProject = File.Exists(Path.Combine(localPath, "pyproject.toml"));
        sw.Stop();

        if (hasSetupPy || hasPyProject)
        {
            var found = hasSetupPy ? "setup.py" : "pyproject.toml";
            return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
                $"Package descriptor found: {found}", sw.Elapsed, null));
        }

        return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
            $"Neither setup.py nor pyproject.toml found in {localPath}", sw.Elapsed, null));
    }
}
