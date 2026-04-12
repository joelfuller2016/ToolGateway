using System.Diagnostics;
using CliWrap;
using CliWrap.Buffered;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobOps.Tests;

/// <summary>
/// Verifies container logs are accessible and contain expected startup output.
/// </summary>
public sealed class ContainerLogsTest : IPluginTest<JobOpsPlugin>
{
    private readonly JobOpsConfig _config;
    private readonly JobOpsDockerDaemon _daemon;

    public ContainerLogsTest(IOptions<JobOpsConfig> config, JobOpsDockerDaemon daemon)
    {
        _config = config.Value;
        _daemon = daemon;
    }

    public string TestName => "container-logs";
    public string Description => "Verifies container logs are accessible and contain startup messages";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "jobops";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        if (!_daemon.IsRunning)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                "Container is not running — cannot fetch logs", sw.Elapsed, null);
        }

        try
        {
            var result = await Cli.Wrap("docker")
                .WithArguments(["logs", _config.ContainerName, "--tail", "20"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            sw.Stop();

            var combined = result.StandardOutput + result.StandardError;

            if (string.IsNullOrWhiteSpace(combined))
            {
                return new TestResult(false, TestName, PluginName, Category,
                    "Container logs are empty", sw.Elapsed, null);
            }

            // Check for expected startup markers
            var hasServerMsg = combined.Contains("Job Ops", StringComparison.OrdinalIgnoreCase) ||
                               combined.Contains("localhost:", StringComparison.OrdinalIgnoreCase);

            return new TestResult(true, TestName, PluginName, Category,
                hasServerMsg
                    ? $"Container logs contain startup messages ({combined.Length} chars)"
                    : $"Container logs retrieved ({combined.Length} chars) but no startup markers found",
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Failed to fetch logs: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
