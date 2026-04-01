using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.LinkedInEasyApply.Tests;

/// <summary>
/// Verifies that the selenium Python package is installed and importable.
/// </summary>
public sealed class SeleniumCheckTest : IPluginTest<LinkedInEasyApplyPlugin>
{
    private readonly LinkedInEasyApplyConfig _config;

    public SeleniumCheckTest(IOptions<LinkedInEasyApplyConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "selenium-check";
    public string Description => "Verifies selenium Python package is installed and importable";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "linkedin-easy-apply";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        var psi = new ProcessStartInfo("python", "-c \"import selenium; print(selenium.__version__)\"")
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
                    $"selenium version {output.Trim()} is installed", sw.Elapsed, null);
            }

            var detail = string.IsNullOrWhiteSpace(error) ? output : error;
            return new TestResult(false, TestName, PluginName, Category,
                $"selenium is not importable (exit {proc.ExitCode}). Run: pip install -r requirements.txt",
                sw.Elapsed, detail.Trim());
        }
    }
}
