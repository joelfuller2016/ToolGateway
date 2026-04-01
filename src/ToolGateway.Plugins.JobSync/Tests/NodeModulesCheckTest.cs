using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobSync.Tests;

/// <summary>
/// Checks that node_modules exists in the local repository, indicating npm install has been run.
/// </summary>
public sealed class NodeModulesCheckTest : IPluginTest<JobSyncPlugin>
{
    private readonly JobSyncConfig _config;

    public NodeModulesCheckTest(IOptions<JobSyncConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "node-modules-check";
    public string Description => "Checks node_modules directory exists (npm install has been run)";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "jobsync";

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

        var nodeModulesPath = Path.Combine(localPath, "node_modules");
        sw.Stop();

        if (Directory.Exists(nodeModulesPath))
        {
            return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
                $"node_modules exists at {nodeModulesPath}", sw.Elapsed, null));
        }

        return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
            $"node_modules not found at {nodeModulesPath}. Run: npm install",
            sw.Elapsed, null));
    }
}
