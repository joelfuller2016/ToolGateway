using System.Diagnostics;
using System.Net.Sockets;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.OpenCli.Tests;

/// <summary>
/// Checks whether the configured daemon port is reachable (daemon running) or available (port free).
/// </summary>
public sealed class DaemonPortAvailableTest : IPluginTest<OpenCliPlugin>
{
    private readonly OpenCliConfig _config;

    public DaemonPortAvailableTest(IOptions<OpenCliConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "daemon-port-available";
    public string Description => "Checks whether the daemon port is reachable or available for binding";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "opencli";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            // First try to reach the daemon
            using var httpClient = new HttpClient
            {
                BaseAddress = new Uri($"http://localhost:{_config.DaemonPort}"),
                Timeout = TimeSpan.FromSeconds(3)
            };

            try
            {
                var response = await httpClient.GetAsync("/status", ct);
                sw.Stop();

                if (response.IsSuccessStatusCode)
                {
                    return new TestResult(true, TestName, PluginName, Category,
                        $"Daemon is already running on port {_config.DaemonPort}", sw.Elapsed, null);
                }
            }
            catch (HttpRequestException)
            {
                // Port not reachable - check if it is free
            }

            // Check if the port is free by attempting a TCP connect
            using var tcpClient = new TcpClient();
            try
            {
                await tcpClient.ConnectAsync("127.0.0.1", _config.DaemonPort, ct);
                sw.Stop();
                // If connect succeeds, something else is listening
                return new TestResult(false, TestName, PluginName, Category,
                    $"Port {_config.DaemonPort} is in use by another process", sw.Elapsed, null);
            }
            catch (SocketException)
            {
                sw.Stop();
                // Connection refused means the port is free
                return new TestResult(true, TestName, PluginName, Category,
                    $"Port {_config.DaemonPort} is available", sw.Elapsed, null);
            }
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Port check failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
