using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.LinkedInEasyApply.Tests;

/// <summary>
/// Checks that config.py exists in the local repository and contains the expected credential placeholders.
/// </summary>
public sealed class ConfigTemplateTest : IPluginTest<LinkedInEasyApplyPlugin>
{
    private readonly LinkedInEasyApplyConfig _config;

    public ConfigTemplateTest(IOptions<LinkedInEasyApplyConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "config-template";
    public string Description => "Checks config file exists (config.yaml or config.py) with credential fields";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "linkedin-easy-apply";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var localPath = _config.LocalPath ?? "";

        // This repo uses config.yaml (not config.py)
        string? configPath = null;
        string? configName = null;
        foreach (var name in new[] { "config.yaml", "config.yml", "config.py" })
        {
            var path = Path.Combine(localPath, name);
            if (File.Exists(path)) { configPath = path; configName = name; break; }
        }

        if (configPath == null)
        {
            sw.Stop();
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                $"No config file found at {localPath} (checked config.yaml, config.yml, config.py)", sw.Elapsed, null));
        }

        var content = File.ReadAllText(configPath);
        var hasEmail = content.Contains("email", StringComparison.OrdinalIgnoreCase)
                    || content.Contains("username", StringComparison.OrdinalIgnoreCase);
        var hasPassword = content.Contains("password", StringComparison.OrdinalIgnoreCase);

        sw.Stop();

        if (hasEmail && hasPassword)
            return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
                $"{configName} contains credential fields", sw.Elapsed, null));

        var missing = new List<string>();
        if (!hasEmail) missing.Add("email");
        if (!hasPassword) missing.Add("password");
        return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
            $"{configName} missing: {string.Join(", ", missing)}", sw.Elapsed, null));
    }
}
