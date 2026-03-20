using System.Diagnostics;
using CliWrap;
using CliWrap.Buffered;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.OpenCli.Tests;

/// <summary>
/// Verifies that the opencli CLI tool is installed and accessible.
/// </summary>
public sealed class OpenCliInstalledTest : IPluginTest<OpenCliPlugin>
{
    public string TestName => "opencli-installed";
    public string Description => "Verifies that opencli is installed by running opencli --version or opencli list";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "opencli";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            // Try --version first
            var result = await Cli.Wrap("cmd.exe")
                .WithArguments(["/c", "opencli --version"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            if (result.ExitCode == 0)
            {
                sw.Stop();
                return new TestResult(true, TestName, PluginName, Category,
                    $"OpenCLI {result.StandardOutput.Trim()} detected", sw.Elapsed, null);
            }

            // Fall back to opencli list
            result = await Cli.Wrap("cmd.exe")
                .WithArguments(["/c", "opencli list"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            if (result.ExitCode == 0)
            {
                sw.Stop();
                return new TestResult(true, TestName, PluginName, Category,
                    "OpenCLI is installed (list command succeeded)", sw.Elapsed, null);
            }

            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                "OpenCLI is not installed. Run: npm install -g @jackwener/opencli", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"OpenCLI not found: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
