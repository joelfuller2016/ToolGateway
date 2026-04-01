using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.LinkedInEasyApply.Tests;

/// <summary>
/// Validates that the LinkedInEasyApplyConfig has reasonable and valid values.
/// </summary>
public sealed class ConfigValidTest : IPluginTest<LinkedInEasyApplyPlugin>
{
    private readonly LinkedInEasyApplyConfig _config;

    public ConfigValidTest(IOptions<LinkedInEasyApplyConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "config-valid";
    public string Description => "Validates that the LinkedInEasyApplyConfig properties contain valid values";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "linkedin-easy-apply";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(_config.LocalPath))
            errors.Add("LocalPath is empty or null");

        if (!string.IsNullOrWhiteSpace(_config.RepositoryUrl)
            && !Uri.TryCreate(_config.RepositoryUrl, UriKind.Absolute, out _))
            errors.Add($"RepositoryUrl is not a valid URI: {_config.RepositoryUrl}");

        if (!string.IsNullOrWhiteSpace(_config.PostInstallCommand)
            && _config.PostInstallCommand.Length > 512)
            errors.Add("PostInstallCommand exceeds maximum allowed length of 512 characters");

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
