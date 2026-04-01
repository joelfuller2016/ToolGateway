using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.AiCounsel.Tests;

/// <summary>
/// Unit test that validates AiCounselConfig has valid values.
/// </summary>
public sealed class ConfigValidTest : IPluginTest<AiCounselPlugin>
{
    private readonly AiCounselConfig _config;

    public ConfigValidTest(IOptions<AiCounselConfig> config) => _config = config.Value;

    public string TestName => "config-valid";
    public string Description => "Validates that AiCounselConfig properties contain valid values";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "ai-counsel";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(_config.ZeroRouterUrl))
            errors.Add("ZeroRouterUrl is required");
        else if (!Uri.TryCreate(_config.ZeroRouterUrl, UriKind.Absolute, out var uri) ||
                 (uri.Scheme != "http" && uri.Scheme != "https"))
            errors.Add($"ZeroRouterUrl '{_config.ZeroRouterUrl}' is not a valid HTTP URL");

        if (string.IsNullOrWhiteSpace(_config.LocalPath))
            errors.Add("LocalPath is required");
        else if (!Directory.Exists(_config.LocalPath))
            errors.Add($"LocalPath '{_config.LocalPath}' does not exist");

        if (string.IsNullOrWhiteSpace(_config.PythonPath))
            errors.Add("PythonPath is required");
        else if (!File.Exists(_config.PythonPath))
            errors.Add($"PythonPath '{_config.PythonPath}' does not exist");

        if (_config.TimeoutSeconds is < 1 or > 600)
            errors.Add($"TimeoutSeconds {_config.TimeoutSeconds} is outside valid range 1-600");

        if (_config.DefaultRounds is < 1 or > 10)
            errors.Add($"DefaultRounds {_config.DefaultRounds} is outside valid range 1-10");

        if (string.IsNullOrWhiteSpace(_config.DefaultModel))
            errors.Add("DefaultModel is required");

        sw.Stop();
        return Task.FromResult(new TestResult(
            errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Configuration is valid" : $"Errors: {string.Join("; ", errors)}",
            sw.Elapsed, null));
    }
}
