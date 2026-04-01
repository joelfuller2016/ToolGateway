using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.LinkedInEasyApply.Tests;

/// <summary>
/// Checks that requirements.txt exists in the local repository and contains the selenium dependency.
/// </summary>
public sealed class RequirementsFileTest : IPluginTest<LinkedInEasyApplyPlugin>
{
    private readonly LinkedInEasyApplyConfig _config;

    public RequirementsFileTest(IOptions<LinkedInEasyApplyConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "requirements-file";
    public string Description => "Checks requirements.txt exists and contains selenium";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "linkedin-easy-apply";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        var reqPath = Path.Combine(_config.LocalPath ?? "", "requirements.txt");
        if (!File.Exists(reqPath))
        {
            sw.Stop();
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                $"requirements.txt not found at {reqPath}", sw.Elapsed, null));
        }

        var lines = File.ReadAllLines(reqPath)
            .Where(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith('#'))
            .ToList();

        var hasSelenium = lines.Any(l => l.ToLowerInvariant().Contains("selenium"));
        sw.Stop();

        if (!hasSelenium)
        {
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                $"requirements.txt has {lines.Count} dependencies but 'selenium' was not found",
                sw.Elapsed, null));
        }

        return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
            $"requirements.txt has {lines.Count} dependencies including selenium", sw.Elapsed, null));
    }
}
