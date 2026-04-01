using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobFunnel.Tests;

/// <summary>
/// Checks that setup.py or setup.cfg declares install_requires, confirming dependency metadata is present.
/// </summary>
public sealed class RequirementsCheckTest : IPluginTest<JobFunnelPlugin>
{
    private readonly JobFunnelConfig _config;

    public RequirementsCheckTest(IOptions<JobFunnelConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "requirements-check";
    public string Description => "Checks dependency metadata exists (pyproject.toml, requirements.txt, setup.py, or setup.cfg)";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "jobfunnel";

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

        // Check pyproject.toml first (modern Python standard)
        var pyprojectPath = Path.Combine(localPath, "pyproject.toml");
        if (File.Exists(pyprojectPath))
        {
            var content = File.ReadAllText(pyprojectPath);
            if (content.Contains("dependencies", StringComparison.Ordinal) || content.Contains("requires", StringComparison.Ordinal))
            {
                sw.Stop();
                return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
                    "pyproject.toml contains dependency definitions", sw.Elapsed, null));
            }
        }

        // Check requirements.txt
        var reqPath = Path.Combine(localPath, "requirements.txt");
        if (File.Exists(reqPath))
        {
            var lines = File.ReadAllLines(reqPath).Where(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith('#')).ToList();
            sw.Stop();
            return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
                $"requirements.txt has {lines.Count} dependencies", sw.Elapsed, null));
        }

        // Check setup.py / setup.cfg
        foreach (var name in new[] { "setup.py", "setup.cfg" })
        {
            var path = Path.Combine(localPath, name);
            if (File.Exists(path) && File.ReadAllText(path).Contains("install_requires", StringComparison.Ordinal))
            {
                sw.Stop();
                return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
                    $"{name} contains install_requires", sw.Elapsed, null));
            }
        }

        sw.Stop();
        return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
            $"No dependency metadata found in {localPath}", sw.Elapsed, null));
    }
}
