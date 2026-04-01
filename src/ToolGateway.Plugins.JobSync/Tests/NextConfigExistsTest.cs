using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobSync.Tests;

/// <summary>
/// Checks that a Next.js configuration file exists in the local repository.
/// </summary>
public sealed class NextConfigExistsTest : IPluginTest<JobSyncPlugin>
{
    private readonly JobSyncConfig _config;

    public NextConfigExistsTest(IOptions<JobSyncConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "next-config-exists";
    public string Description => "Checks for next.config.js, next.config.mjs, or next.config.ts";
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

        var candidates = new[] { "next.config.js", "next.config.mjs", "next.config.ts" };
        var found = candidates.FirstOrDefault(name => File.Exists(Path.Combine(localPath, name)));
        sw.Stop();

        if (found != null)
        {
            return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
                $"Next.js config found: {found}", sw.Elapsed, null));
        }

        return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
            $"No Next.js config file found in {localPath} (checked: {string.Join(", ", candidates)})",
            sw.Elapsed, null));
    }
}
