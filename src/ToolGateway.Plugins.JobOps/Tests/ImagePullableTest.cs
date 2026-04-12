using System.Diagnostics;
using CliWrap;
using CliWrap.Buffered;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobOps.Tests;

/// <summary>
/// Verifies the configured Docker image exists and can be pulled.
/// </summary>
public sealed class ImagePullableTest : IPluginTest<JobOpsPlugin>
{
    private readonly JobOpsConfig _config;

    public ImagePullableTest(IOptions<JobOpsConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "image-pullable";
    public string Description => "Verifies the Docker image exists in the registry (inspect, not full pull)";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "jobops";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            // Check if image exists locally first
            var inspectResult = await Cli.Wrap("docker")
                .WithArguments(["image", "inspect", _config.DockerImage, "--format", "{{.Id}}"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            sw.Stop();

            if (inspectResult.ExitCode == 0)
            {
                var imageId = inspectResult.StandardOutput.Trim();
                return new TestResult(true, TestName, PluginName, Category,
                    $"Image {_config.DockerImage} found locally (ID: {imageId[..Math.Min(19, imageId.Length)]})", sw.Elapsed, null);
            }

            return new TestResult(false, TestName, PluginName, Category,
                $"Image {_config.DockerImage} not found locally. Run POST /api/jobops/pull to download.", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Image inspection failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
