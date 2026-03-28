using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.FlareSolverr.Tests;

/// <summary>
/// Verifies that the FlareSolverr binary exists at the configured path.
/// </summary>
public sealed class BinaryExistsTest : IPluginTest<FlareSolverrPlugin>
{
    private readonly FlareSolverrConfig _config;

    public BinaryExistsTest(IOptions<FlareSolverrConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "binary-exists";
    public string Description => "Verifies that flaresolverr.exe exists at the configured LocalPath";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "flaresolverr";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        if (string.IsNullOrWhiteSpace(_config.LocalPath))
        {
            sw.Stop();
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                "LocalPath is not configured", sw.Elapsed, null));
        }

        var binaryPath = Path.Combine(_config.LocalPath, "flaresolverr.exe");
        var exists = File.Exists(binaryPath);

        if (!exists)
        {
            // Check subdirectories
            exists = Directory.Exists(_config.LocalPath) &&
                     Directory.EnumerateFiles(_config.LocalPath, "flaresolverr.exe", SearchOption.AllDirectories).Any();
        }

        sw.Stop();
        return Task.FromResult(new TestResult(
            exists,
            TestName,
            PluginName,
            Category,
            exists ? $"Binary found at {_config.LocalPath}" : $"flaresolverr.exe not found in {_config.LocalPath}",
            sw.Elapsed,
            null));
    }
}
