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
            // Use a dedicated timeout independent of the outer ct to avoid confusion
            using var httpCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            httpCts.CancelAfter(TimeSpan.FromSeconds(3));

            using var httpClient = new HttpClient
            {
                BaseAddress = new Uri($"http://localhost:{_config.DaemonPort}"),
                Timeout = TimeSpan.FromSeconds(3)
            };
            httpClient.DefaultRequestHeaders.Add("X-OpenCLI", "1");

            try
            {
                var response = await httpClient.GetAsync("/status", httpCts.Token);
                sw.Stop();

                // 200 = daemon running, 403 = daemon running with CSRF (v1.3.1+)
                if (response.IsSuccessStatusCode
                    || response.StatusCode == System.Net.HttpStatusCode.Forbidden)
                {
                    return new TestResult(true, TestName, PluginName, Category,
                        $"Daemon is already running on port {_config.DaemonPort}", sw.Elapsed, null);
                }

                // Non-2xx/403: something is listening but it's not the daemon
                return new TestResult(false, TestName, PluginName, Category,
                    $"Port {_config.DaemonPort} responded but not as a daemon (HTTP {(int)response.StatusCode})",
                    sw.Elapsed, null);
            }
            catch (HttpRequestException)
            {
                // Connection refused - port is free, that's fine
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                // HTTP timeout (not the outer ct) - daemon may exist but is slow
            }

            // Verify port is actually free via TCP
            using var tcpClient = new TcpClient();
            try
            {
                using var tcpCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                tcpCts.CancelAfter(TimeSpan.FromSeconds(2));
                await tcpClient.ConnectAsync("127.0.0.1", _config.DaemonPort, tcpCts.Token);
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Port {_config.DaemonPort} is in use by another process", sw.Elapsed, null);
            }
            catch (SocketException)
            {
                sw.Stop();
                return new TestResult(true, TestName, PluginName, Category,
                    $"Port {_config.DaemonPort} is available", sw.Elapsed, null);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Port {_config.DaemonPort} TCP probe timed out", sw.Elapsed, null);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                "Test was cancelled", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Port check failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
