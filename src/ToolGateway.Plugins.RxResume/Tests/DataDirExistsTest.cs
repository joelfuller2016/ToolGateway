using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.RxResume.Tests;

public sealed class DataDirExistsTest : IPluginTest<RxResumePlugin>
{
    private readonly RxResumeConfig _config;
    public DataDirExistsTest(IOptions<RxResumeConfig> config) => _config = config.Value;

    public string TestName => "data-dir-exists";
    public string Description => "Verifies data directory exists, is writable, and compose file is generated";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "rxresume";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        if (!Directory.Exists(_config.DataDir))
            errors.Add($"DataDir does not exist: {_config.DataDir}");

        var composePath = Path.Combine(_config.DataDir, "compose.yml");
        if (!File.Exists(composePath))
            errors.Add($"compose.yml not found at {composePath}");

        if (Directory.Exists(_config.DataDir))
        {
            try
            {
                var testFile = Path.Combine(_config.DataDir, $".write-test-{Guid.NewGuid():N}");
                File.WriteAllText(testFile, "test");
                File.Delete(testFile);
            }
            catch (Exception ex)
            {
                errors.Add($"DataDir not writable: {ex.Message}");
            }
        }

        sw.Stop();
        return Task.FromResult(errors.Count == 0
            ? new TestResult(true, TestName, PluginName, Category, $"DataDir OK: {_config.DataDir}, compose.yml present", sw.Elapsed, null)
            : new TestResult(false, TestName, PluginName, Category, string.Join("; ", errors), sw.Elapsed, null));
    }
}
