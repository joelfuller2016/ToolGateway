using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobOps.Tests;

/// <summary>
/// Verifies the job-ops container is running and the /health endpoint responds.
/// </summary>
public sealed class ContainerStartupTest : IPluginTest<JobOpsPlugin>
{
    private readonly JobOpsDockerDaemon _daemon;
    private readonly JobOpsConfig _config;

    public ContainerStartupTest(JobOpsDockerDaemon daemon, IOptions<JobOpsConfig> config)
    {
        _daemon = daemon;
        _config = config.Value;
    }

    public string TestName => "container-startup";
    public string Description => "Verifies the job-ops container is running and /health responds 200";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "jobops";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            if (!_daemon.DockerAvailable)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "Docker is not available — cannot check container", sw.Elapsed, _daemon.LastError);
            }

            if (!_daemon.IsRunning)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Container is not running. Last error: {_daemon.LastError ?? "none"}", sw.Elapsed, _daemon.LastError);
            }

            using var httpClient = new HttpClient
            {
                BaseAddress = new Uri($"http://localhost:{_config.HostPort}"),
                Timeout = TimeSpan.FromSeconds(10)
            };

            var response = await httpClient.GetAsync("/health", ct);
            sw.Stop();

            if (response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                return new TestResult(true, TestName, PluginName, Category,
                    $"Container healthy on port {_config.HostPort}: {body}", sw.Elapsed, null);
            }

            return new TestResult(false, TestName, PluginName, Category,
                $"Container /health returned {response.StatusCode}", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Container health check failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
