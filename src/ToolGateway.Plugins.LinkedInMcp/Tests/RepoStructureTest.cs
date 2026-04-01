using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.LinkedInMcp.Tests;

/// <summary>
/// Checks that the local repository contains key structural files: README.md, at least one .py file,
/// and either pyproject.toml or setup.py.
/// </summary>
public sealed class RepoStructureTest : IPluginTest<LinkedInMcpPlugin>
{
    private readonly LinkedInMcpConfig _config;

    public RepoStructureTest(IOptions<LinkedInMcpConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "repo-structure";
    public string Description => "Checks that the repo has README.md, at least one .py file, and pyproject.toml or setup.py";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "linkedin-mcp";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var localPath = _config.LocalPath ?? "";

        if (!Directory.Exists(localPath))
        {
            sw.Stop();
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                $"Repository directory not found: {localPath}", sw.Elapsed, null));
        }

        var missing = new List<string>();

        if (!File.Exists(Path.Combine(localPath, "README.md")))
            missing.Add("README.md");

        var pyFiles = Directory.GetFiles(localPath, "*.py", SearchOption.AllDirectories);
        if (pyFiles.Length == 0)
            missing.Add("at least one .py file in repository");

        var hasPyProject = File.Exists(Path.Combine(localPath, "pyproject.toml"));
        var hasSetupPy = File.Exists(Path.Combine(localPath, "setup.py"));
        if (!hasPyProject && !hasSetupPy)
            missing.Add("pyproject.toml or setup.py");

        sw.Stop();

        if (missing.Count == 0)
        {
            return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
                $"Repository structure is valid at {localPath}", sw.Elapsed, null));
        }

        return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
            $"Missing repository files: {string.Join(", ", missing)}", sw.Elapsed, null));
    }
}
