using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.OpenCli.Tests;

/// <summary>
/// Starts the daemon if not already running and verifies the /status endpoint returns ok.
/// </summary>
public sealed class DaemonStartupTest : IPluginTest<OpenCliPlugin>
{
    private readonly DaemonManager _daemonManager;
    private readonly OpenCliConfig _config;

    public DaemonStartupTest(DaemonManager daemonManager, IOptions<OpenCliConfig> config)
    {
        _daemonManager = daemonManager;
        _config = config.Value;
    }

    public string TestName => "daemon-startup";
    public string Description => "Starts the daemon and verifies the /status endpoint responds successfully";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "opencli";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            // If daemon is not running, attempt a restart
            if (!_daemonManager.IsRunning)
            {
                await _daemonManager.RestartAsync(ct);
                // RestartAsync already waits 3s internally (1s kill + 2s spawn)
                await Task.Delay(500, ct);
            }

            using var httpClient = new HttpClient
            {
                BaseAddress = new Uri($"http://localhost:{_config.DaemonPort}"),
                Timeout = TimeSpan.FromSeconds(5)
            };
            httpClient.DefaultRequestHeaders.Add("X-OpenCLI", "1");

            var response = await httpClient.GetAsync("/status", ct);
            sw.Stop();

            if (response.IsSuccessStatusCode
                || response.StatusCode == System.Net.HttpStatusCode.Forbidden)
            {
                return new TestResult(true, TestName, PluginName, Category,
                    $"Daemon started and responding to /status{(response.StatusCode == System.Net.HttpStatusCode.Forbidden ? " (CSRF-protected)" : "")}", sw.Elapsed, null);
            }

            return new TestResult(false, TestName, PluginName, Category,
                $"Daemon /status returned {response.StatusCode}", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Daemon startup failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
