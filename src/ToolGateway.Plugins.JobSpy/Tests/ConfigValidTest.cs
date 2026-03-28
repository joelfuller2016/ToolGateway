using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobSpy.Tests;

/// <summary>
/// Validates that the JobSpyConfig has reasonable and valid values.
/// </summary>
public sealed class ConfigValidTest : IPluginTest<JobSpyPlugin>
{
    private readonly JobSpyConfig _config;

    public ConfigValidTest(IOptions<JobSpyConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "config-valid";
    public string Description => "Validates that the JobSpyConfig properties contain valid values";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "jobspy";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        if (_config.DaemonPort is < 1 or > 65535)
            errors.Add($"DaemonPort {_config.DaemonPort} is outside valid range 1-65535");

        if (_config.TimeoutSeconds <= 0)
            errors.Add($"TimeoutSeconds must be positive, got {_config.TimeoutSeconds}");

        if (string.IsNullOrWhiteSpace(_config.LocalPath))
            errors.Add("LocalPath is empty or null");

        if (!string.IsNullOrWhiteSpace(_config.PythonPath)
            && Path.IsPathRooted(_config.PythonPath)
            && !File.Exists(_config.PythonPath))
            errors.Add($"Configured PythonPath does not exist: {_config.PythonPath}");

        if (!string.IsNullOrWhiteSpace(_config.ProxyUrl)
            && !Uri.TryCreate(_config.ProxyUrl, UriKind.Absolute, out _))
            errors.Add($"ProxyUrl is not a valid URI: {_config.ProxyUrl}");

        sw.Stop();

        if (errors.Count == 0)
        {
            return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
                "Configuration is valid", sw.Elapsed, null));
        }

        return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
            $"Configuration errors: {string.Join("; ", errors)}", sw.Elapsed, null));
    }
}
