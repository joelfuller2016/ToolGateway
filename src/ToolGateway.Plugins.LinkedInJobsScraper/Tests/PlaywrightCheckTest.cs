using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.LinkedInJobsScraper.Tests;

/// <summary>
/// Verifies that the playwright Python package is installed and importable.
/// </summary>
public sealed class PlaywrightCheckTest : IPluginTest<LinkedInJobsScraperPlugin>
{
    private readonly LinkedInJobsScraperConfig _config;

    public PlaywrightCheckTest(IOptions<LinkedInJobsScraperConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "playwright-check";
    public string Description => "Verifies playwright Python package is installed and importable";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "linkedin-jobs-scraper";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        var psi = new ProcessStartInfo("python", "-c \"import playwright.sync_api; print('ok')\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        Process? proc;
        try
        {
            proc = Process.Start(psi);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                "Could not start Python process", sw.Elapsed, ex.Message);
        }

        if (proc == null)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                "Could not start Python", sw.Elapsed, null);
        }

        using (proc)
        {
            var output = await proc.StandardOutput.ReadToEndAsync(ct);
            var error = await proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            sw.Stop();

            if (proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(output))
            {
                return new TestResult(true, TestName, PluginName, Category,
                    $"playwright is installed and importable", sw.Elapsed, null);
            }

            var detail = string.IsNullOrWhiteSpace(error) ? output : error;
            return new TestResult(false, TestName, PluginName, Category,
                $"playwright is not importable (exit {proc.ExitCode}). Run: pip install playwright && playwright install",
                sw.Elapsed, detail.Trim());
        }
    }
}
