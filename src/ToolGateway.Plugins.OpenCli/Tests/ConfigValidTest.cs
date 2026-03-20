using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.OpenCli.Tests;

/// <summary>
/// Validates that the OpenCliConfig has reasonable and valid values.
/// </summary>
public sealed class ConfigValidTest : IPluginTest<OpenCliPlugin>
{
    private readonly OpenCliConfig _config;

    public ConfigValidTest(IOptions<OpenCliConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "config-valid";
    public string Description => "Validates that the OpenCliConfig properties contain valid values";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "opencli";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        if (_config.DaemonPort is < 1 or > 65535)
            errors.Add($"DaemonPort {_config.DaemonPort} is outside valid range 1-65535");

        if (_config.CommandTimeoutSeconds <= 0)
            errors.Add($"CommandTimeoutSeconds must be positive, got {_config.CommandTimeoutSeconds}");

        if (string.IsNullOrWhiteSpace(_config.LocalPath))
            errors.Add("LocalPath is empty or null");

        if (!string.IsNullOrWhiteSpace(_config.NodePath)
            && Path.IsPathRooted(_config.NodePath)
            && !File.Exists(_config.NodePath))
            errors.Add($"Configured NodePath does not exist: {_config.NodePath}");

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
