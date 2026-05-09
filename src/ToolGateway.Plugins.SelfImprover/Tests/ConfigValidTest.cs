using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

/// <summary>
/// Validates that the SelfImproverConfig has reasonable and valid values.
/// </summary>
public sealed class ConfigValidTest : IPluginTest<SelfImproverPlugin>
{
    private readonly SelfImproverConfig _config;

    public ConfigValidTest(IOptions<SelfImproverConfig> config) => _config = config.Value;

    public string TestName => "config-valid";
    public string Description => "Validates that the SelfImproverConfig properties contain valid values";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "self-improver";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(_config.ZeroRouterUrl))
            errors.Add("ZeroRouterUrl is required");
        else if (!Uri.TryCreate(_config.ZeroRouterUrl, UriKind.Absolute, out var uri) ||
                 (uri.Scheme != "http" && uri.Scheme != "https"))
            errors.Add($"ZeroRouterUrl '{_config.ZeroRouterUrl}' is not a valid HTTP URL");

        if (string.IsNullOrWhiteSpace(_config.DefaultModel))
            errors.Add("DefaultModel is required");

        if (_config.MaxRefineIterations <= 0)
            errors.Add($"MaxRefineIterations {_config.MaxRefineIterations} must be greater than 0");

        if (_config.ScoreThreshold is < 0 or > 100)
            errors.Add($"ScoreThreshold {_config.ScoreThreshold} is outside valid range 0-100");

        if (_config.Temperature is < 0.0 or > 2.0)
            errors.Add($"Temperature {_config.Temperature} is outside valid range 0.0-2.0");

        if (_config.MaxTokens <= 0)
            errors.Add($"MaxTokens {_config.MaxTokens} must be greater than 0");

        if (_config.TimeoutSeconds <= 0)
            errors.Add($"TimeoutSeconds {_config.TimeoutSeconds} must be greater than 0");

        sw.Stop();
        return Task.FromResult(new TestResult(
            Passed: errors.Count == 0,
            TestName,
            PluginName,
            Category,
            errors.Count == 0 ? "Configuration is valid" : $"Configuration errors: {string.Join("; ", errors)}",
            sw.Elapsed,
            null));
    }
}
