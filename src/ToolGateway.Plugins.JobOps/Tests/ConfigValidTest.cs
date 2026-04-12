using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobOps.Tests;

/// <summary>
/// Validates that the JobOpsConfig has reasonable and valid values.
/// </summary>
public sealed class ConfigValidTest : IPluginTest<JobOpsPlugin>
{
    private readonly JobOpsConfig _config;

    public ConfigValidTest(IOptions<JobOpsConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "config-valid";
    public string Description => "Validates that all JobOpsConfig properties contain valid values";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "jobops";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        if (_config.HostPort is < 1 or > 65535)
            errors.Add($"HostPort {_config.HostPort} is outside valid range 1-65535");

        if (_config.ContainerPort is < 1 or > 65535)
            errors.Add($"ContainerPort {_config.ContainerPort} is outside valid range 1-65535");

        if (_config.TimeoutSeconds <= 0)
            errors.Add($"TimeoutSeconds must be positive, got {_config.TimeoutSeconds}");

        if (string.IsNullOrWhiteSpace(_config.DockerImage))
            errors.Add("DockerImage is empty or null");

        if (string.IsNullOrWhiteSpace(_config.ContainerName))
            errors.Add("ContainerName is empty or null");

        if (string.IsNullOrWhiteSpace(_config.DataDir))
            errors.Add("DataDir is empty or null");

        if (!string.IsNullOrWhiteSpace(_config.EnvFilePath)
            && Path.IsPathRooted(_config.EnvFilePath)
            && !File.Exists(_config.EnvFilePath))
            errors.Add($"Configured EnvFilePath does not exist: {_config.EnvFilePath}");

        // BasicAuth: if user is set, password must be set too
        if (!string.IsNullOrWhiteSpace(_config.BasicAuthUser) &&
            string.IsNullOrWhiteSpace(_config.BasicAuthPassword))
            errors.Add("BasicAuthUser is set but BasicAuthPassword is empty");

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
