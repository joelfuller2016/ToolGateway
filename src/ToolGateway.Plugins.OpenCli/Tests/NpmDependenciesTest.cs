using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.OpenCli.Tests;

/// <summary>
/// Checks whether node_modules exists in the local repository, indicating dependencies are installed.
/// </summary>
public sealed class NpmDependenciesTest : IPluginTest<OpenCliPlugin>
{
    private readonly OpenCliConfig _config;

    public NpmDependenciesTest(IOptions<OpenCliConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "npm-dependencies";
    public string Description => "Checks that node_modules exists in the local repository directory";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "opencli";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        var path = _config.LocalPath;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            sw.Stop();
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                "Repository directory does not exist", sw.Elapsed, null));
        }

        var nodeModulesPath = Path.Combine(path, "node_modules");
        var exists = Directory.Exists(nodeModulesPath);
        sw.Stop();

        if (exists)
        {
            return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
                $"node_modules found at {nodeModulesPath}", sw.Elapsed, null));
        }

        return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
            $"node_modules not found. Run: cd \"{path}\" && npm install", sw.Elapsed, null));
    }
}
