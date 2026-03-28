using System.Diagnostics;
using CliWrap;
using CliWrap.Buffered;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobSpy.Tests;

/// <summary>
/// Verifies that Python is installed and accessible.
/// </summary>
public sealed class PythonInstalledTest : IPluginTest<JobSpyPlugin>
{
    public string TestName => "python-installed";
    public string Description => "Verifies that python --version succeeds and returns a valid version string";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "jobspy";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var result = await Cli.Wrap("python")
                .WithArguments(["--version"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            sw.Stop();

            if (result.ExitCode == 0 && result.StandardOutput.Trim().StartsWith("Python"))
            {
                return new TestResult(true, TestName, PluginName, Category,
                    $"{result.StandardOutput.Trim()} detected", sw.Elapsed, null);
            }

            return new TestResult(false, TestName, PluginName, Category,
                "python --version did not return a valid version", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Python not found: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
