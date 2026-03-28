using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.FlareSolverr.Tests;

/// <summary>
/// Validates that the FlareSolverr configuration contains valid values.
/// </summary>
public sealed class ConfigValidTest : IPluginTest<FlareSolverrPlugin>
{
    private readonly FlareSolverrConfig _config;

    public ConfigValidTest(IOptions<FlareSolverrConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "config-valid";
    public string Description => "Validates that the FlareSolverrConfig properties contain valid values";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "flaresolverr";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(_config.BaseUrl))
            errors.Add("BaseUrl is required");
        else if (!Uri.TryCreate(_config.BaseUrl, UriKind.Absolute, out var uri) ||
                 (uri.Scheme != "http" && uri.Scheme != "https"))
            errors.Add($"BaseUrl '{_config.BaseUrl}' is not a valid HTTP URL");

        if (_config.TimeoutSeconds is < 1 or > 300)
            errors.Add($"TimeoutSeconds {_config.TimeoutSeconds} is outside valid range 1-300");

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
