using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobSpy.Tests;

/// <summary>
/// Starts the daemon if not already running and verifies the /health endpoint returns ok.
/// </summary>
public sealed class DaemonStartupTest : IPluginTest<JobSpyPlugin>
{
    private readonly JobSpyDaemon _daemon;
    private readonly JobSpyConfig _config;

    public DaemonStartupTest(JobSpyDaemon daemon, IOptions<JobSpyConfig> config)
    {
        _daemon = daemon;
        _config = config.Value;
    }

    public string TestName => "daemon-startup";
    public string Description => "Starts the daemon and verifies the /health endpoint responds successfully";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "jobspy";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            // If daemon is not running, attempt a restart
            if (!_daemon.IsRunning)
            {
                await _daemon.RestartAsync(ct);
                // RestartAsync already waits internally (1s kill + 3s spawn)
                await Task.Delay(500, ct);
            }

            using var httpClient = new HttpClient
            {
                BaseAddress = new Uri($"http://localhost:{_config.DaemonPort}"),
                Timeout = TimeSpan.FromSeconds(5)
            };

            var response = await httpClient.GetAsync("/health", ct);
            sw.Stop();

            if (response.IsSuccessStatusCode)
            {
                return new TestResult(true, TestName, PluginName, Category,
                    $"Daemon started and responding to /health on port {_config.DaemonPort}", sw.Elapsed, null);
            }

            return new TestResult(false, TestName, PluginName, Category,
                $"Daemon /health returned {response.StatusCode}", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Daemon startup failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
