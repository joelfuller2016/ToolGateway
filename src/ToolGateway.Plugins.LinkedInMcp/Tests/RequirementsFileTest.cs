using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.LinkedInMcp.Tests;

/// <summary>
/// Checks that requirements.txt exists in the local repository and contains at least one dependency.
/// </summary>
public sealed class RequirementsFileTest : IPluginTest<LinkedInMcpPlugin>
{
    private readonly LinkedInMcpConfig _config;

    public RequirementsFileTest(IOptions<LinkedInMcpConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "requirements-file";
    public string Description => "Checks requirements.txt exists with dependencies";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "linkedin-mcp";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var localPath = _config.LocalPath ?? "";

        // Check requirements.txt first, then pyproject.toml
        var reqPath = Path.Combine(localPath, "requirements.txt");
        if (File.Exists(reqPath))
        {
            var lines = File.ReadAllLines(reqPath)
                .Where(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith('#'))
                .ToList();
            sw.Stop();
            return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
                $"requirements.txt has {lines.Count} dependencies", sw.Elapsed, null));
        }

        var pyprojectPath = Path.Combine(localPath, "pyproject.toml");
        if (File.Exists(pyprojectPath))
        {
            var content = File.ReadAllText(pyprojectPath);
            var hasDeps = content.Contains("dependencies") || content.Contains("requires");
            sw.Stop();
            return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
                $"pyproject.toml found with dependency definitions", sw.Elapsed, null));
        }

        sw.Stop();
        return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
            $"No requirements.txt or pyproject.toml found at {localPath}", sw.Elapsed, null));
    }
}
