using System.Diagnostics;
using CliWrap;
using CliWrap.Buffered;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.OpenCli.Tests;

/// <summary>
/// Verifies that npm is installed and accessible.
/// </summary>
public sealed class NpmInstalledTest : IPluginTest<OpenCliPlugin>
{
    public string TestName => "npm-installed";
    public string Description => "Verifies that npm --version succeeds and returns a valid version string";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "opencli";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var result = await Cli.Wrap("cmd.exe")
                .WithArguments(["/c", "npm --version"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            sw.Stop();

            if (result.ExitCode == 0 && !string.IsNullOrWhiteSpace(result.StandardOutput))
            {
                return new TestResult(true, TestName, PluginName, Category,
                    $"npm {result.StandardOutput.Trim()} detected", sw.Elapsed, null);
            }

            return new TestResult(false, TestName, PluginName, Category,
                "npm --version did not return a valid version", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"npm not found: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
