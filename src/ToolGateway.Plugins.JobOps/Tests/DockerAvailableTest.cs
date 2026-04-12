using System.Diagnostics;
using CliWrap;
using CliWrap.Buffered;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobOps.Tests;

/// <summary>
/// Verifies that Docker is installed and the daemon is running.
/// </summary>
public sealed class DockerAvailableTest : IPluginTest<JobOpsPlugin>
{
    public string TestName => "docker-available";
    public string Description => "Verifies Docker is installed and the daemon is running";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "jobops";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var result = await Cli.Wrap("docker")
                .WithArguments(["info", "--format", "{{.ServerVersion}}"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            sw.Stop();

            if (result.ExitCode == 0)
            {
                return new TestResult(true, TestName, PluginName, Category,
                    $"Docker available (version {result.StandardOutput.Trim()})", sw.Elapsed, null);
            }

            return new TestResult(false, TestName, PluginName, Category,
                $"Docker daemon not responding (exit {result.ExitCode}): {result.StandardError.Trim()}", sw.Elapsed, result.StandardError);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Docker not found on PATH: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
