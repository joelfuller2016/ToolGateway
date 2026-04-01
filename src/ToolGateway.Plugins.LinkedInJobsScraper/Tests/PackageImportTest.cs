using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.LinkedInJobsScraper.Tests;

/// <summary>
/// Verifies that the linkedin_jobs_scraper Python package is importable.
/// </summary>
public sealed class PackageImportTest : IPluginTest<LinkedInJobsScraperPlugin>
{
    private readonly LinkedInJobsScraperConfig _config;

    public PackageImportTest(IOptions<LinkedInJobsScraperConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "package-import";
    public string Description => "Verifies linkedin_jobs_scraper Python package is importable";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "linkedin-jobs-scraper";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        var psi = new ProcessStartInfo("python",
            "-c \"from linkedin_jobs_scraper import LinkedinScraper; print('ok')\"")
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

            if (proc.ExitCode == 0 && output.Trim() == "ok")
            {
                return new TestResult(true, TestName, PluginName, Category,
                    "linkedin_jobs_scraper.LinkedinScraper is importable", sw.Elapsed, null);
            }

            var detail = string.IsNullOrWhiteSpace(error) ? output : error;
            var localPath = _config.LocalPath ?? "";
            return new TestResult(false, TestName, PluginName, Category,
                $"linkedin_jobs_scraper is not importable (exit {proc.ExitCode}). Run: pip install -e \"{localPath}\"",
                sw.Elapsed, detail.Trim());
        }
    }
}
