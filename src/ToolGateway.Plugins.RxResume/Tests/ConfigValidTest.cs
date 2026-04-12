using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.RxResume.Tests;

public sealed class ConfigValidTest : IPluginTest<RxResumePlugin>
{
    private readonly RxResumeConfig _config;
    public ConfigValidTest(IOptions<RxResumeConfig> config) => _config = config.Value;

    public string TestName => "config-valid";
    public string Description => "Validates all RxResumeConfig properties";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "rxresume";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        if (_config.HostPort is < 1 or > 65535)
            errors.Add($"HostPort {_config.HostPort} outside valid range");
        if (_config.ContainerPort is < 1 or > 65535)
            errors.Add($"ContainerPort {_config.ContainerPort} outside valid range");
        if (string.IsNullOrWhiteSpace(_config.AppImage))
            errors.Add("AppImage is empty");
        if (string.IsNullOrWhiteSpace(_config.ComposeProjectName))
            errors.Add("ComposeProjectName is empty");
        if (string.IsNullOrWhiteSpace(_config.DataDir))
            errors.Add("DataDir is empty");
        if (string.IsNullOrWhiteSpace(_config.AuthSecret) || _config.AuthSecret.Contains("change-me"))
            errors.Add("AuthSecret is still the default — generate one with: openssl rand -hex 32");
        if (_config.TimeoutSeconds <= 0)
            errors.Add("TimeoutSeconds must be positive");

        sw.Stop();
        return Task.FromResult(errors.Count == 0
            ? new TestResult(true, TestName, PluginName, Category, "Configuration valid", sw.Elapsed, null)
            : new TestResult(false, TestName, PluginName, Category, $"Errors: {string.Join("; ", errors)}", sw.Elapsed, null));
    }
}
