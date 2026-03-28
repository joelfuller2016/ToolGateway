using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.ResumeMatcherAI.Tests;

/// <summary>
/// Validates that the ResumeMatcherConfig has reasonable and valid values.
/// </summary>
public sealed class ConfigValidTest : IPluginTest<ResumeMatcherPlugin>
{
    private readonly ResumeMatcherConfig _config;

    public ConfigValidTest(IOptions<ResumeMatcherConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "config-valid";
    public string Description => "Validates that the ResumeMatcherConfig properties contain valid values";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "resume-matcher-ai";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(_config.ZeroRouterUrl))
            errors.Add("ZeroRouterUrl is required");
        else if (!Uri.TryCreate(_config.ZeroRouterUrl, UriKind.Absolute, out var uri) ||
                 (uri.Scheme != "http" && uri.Scheme != "https"))
            errors.Add($"ZeroRouterUrl '{_config.ZeroRouterUrl}' is not a valid HTTP URL");

        if (_config.Temperature is < 0 or > 2)
            errors.Add($"Temperature {_config.Temperature} is outside valid range 0-2");

        if (_config.TimeoutSeconds is < 1 or > 600)
            errors.Add($"TimeoutSeconds {_config.TimeoutSeconds} is outside valid range 1-600");

        if (string.IsNullOrWhiteSpace(_config.Model))
            errors.Add("Model is required");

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
