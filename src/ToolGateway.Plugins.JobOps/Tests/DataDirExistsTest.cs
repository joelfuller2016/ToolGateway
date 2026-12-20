using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobOps.Tests;

/// <summary>
/// Verifies the data directory exists and is writable.
/// </summary>
public sealed class DataDirExistsTest : IPluginTest<JobOpsPlugin>
{
    private readonly JobOpsConfig _config;

    public DataDirExistsTest(IOptions<JobOpsConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "data-dir-exists";
    public string Description => "Verifies the persistent data directory exists and is writable";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "jobops";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        if (string.IsNullOrWhiteSpace(_config.DataDir))
        {
            sw.Stop();
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                "DataDir is not configured", sw.Elapsed, null));
        }

        if (!Directory.Exists(_config.DataDir))
        {
            sw.Stop();
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                $"DataDir does not exist: {_config.DataDir}", sw.Elapsed, null));
        }

        // Check writable by creating a temp file
        try
        {
            var testFile = Path.Combine(_config.DataDir, $".write-test-{Guid.NewGuid():N}");
            File.WriteAllText(testFile, "test");
            File.Delete(testFile);

            sw.Stop();
            return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
                $"DataDir exists and is writable: {_config.DataDir}", sw.Elapsed, null));
        }
        catch (Exception ex)
        {
            sw.Stop();
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                $"DataDir exists but is not writable: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex });
        }
    }
}
