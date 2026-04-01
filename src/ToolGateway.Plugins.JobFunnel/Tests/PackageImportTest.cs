using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobFunnel.Tests;

/// <summary>
/// Verifies that the jobfunnel Python package is importable, using LocalPath on PYTHONPATH if needed.
/// </summary>
public sealed class PackageImportTest : IPluginTest<JobFunnelPlugin>
{
    private readonly JobFunnelConfig _config;

    public PackageImportTest(IOptions<JobFunnelConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "package-import";
    public string Description => "Verifies jobfunnel Python package is importable";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "jobfunnel";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var localPath = _config.LocalPath ?? "";

        var psi = new ProcessStartInfo("python", "-c \"import jobfunnel; print('ok')\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        // Add LocalPath to PYTHONPATH so in-place installs are found
        if (!string.IsNullOrWhiteSpace(localPath))
        {
            var existing = Environment.GetEnvironmentVariable("PYTHONPATH") ?? "";
            psi.EnvironmentVariables["PYTHONPATH"] = string.IsNullOrWhiteSpace(existing)
                ? localPath
                : $"{localPath}{Path.PathSeparator}{existing}";
        }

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
                    "jobfunnel package is importable", sw.Elapsed, null);
            }

            var detail = string.IsNullOrWhiteSpace(error) ? output : error;
            return new TestResult(false, TestName, PluginName, Category,
                $"jobfunnel is not importable (exit {proc.ExitCode}). Run: pip install -e \"{localPath}\"",
                sw.Elapsed, detail.Trim());
        }
    }
}
