using System.Diagnostics;
using CliWrap;
using CliWrap.Buffered;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.RxResume.Tests;

public sealed class DockerComposeAvailableTest : IPluginTest<RxResumePlugin>
{
    public string TestName => "docker-compose-available";
    public string Description => "Verifies Docker Compose is installed and working";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "rxresume";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var result = await Cli.Wrap("docker")
                .WithArguments(["compose", "version"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);
            sw.Stop();

            return result.ExitCode == 0
                ? new TestResult(true, TestName, PluginName, Category, $"Docker Compose: {result.StandardOutput.Trim()}", sw.Elapsed, null)
                : new TestResult(false, TestName, PluginName, Category, "Docker Compose not responding", sw.Elapsed, result.StandardError);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category, $"Docker Compose not found: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
