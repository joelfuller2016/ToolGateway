using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.LinkedInMcp.Tests;

/// <summary>
/// Verifies that core Python dependencies from requirements.txt are importable in the current environment.
/// </summary>
public sealed class PythonDepsCheckTest : IPluginTest<LinkedInMcpPlugin>
{
    private readonly LinkedInMcpConfig _config;

    public PythonDepsCheckTest(IOptions<LinkedInMcpConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "python-deps-check";
    public string Description => "Verifies Python dependencies are importable (requests)";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "linkedin-mcp";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        var psi = new ProcessStartInfo("python", "-c \"import requests; print('ok')\"")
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
                    "Python dependency 'requests' is importable", sw.Elapsed, null);
            }

            var detail = string.IsNullOrWhiteSpace(error) ? output : error;
            return new TestResult(false, TestName, PluginName, Category,
                $"Python dependency check failed (exit {proc.ExitCode}). Run: pip install -r requirements.txt",
                sw.Elapsed, detail.Trim());
        }
    }
}
