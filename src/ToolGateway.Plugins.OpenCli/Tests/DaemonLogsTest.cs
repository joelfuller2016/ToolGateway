using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.OpenCli.Tests;

/// <summary>
/// Verifies that the daemon /logs endpoint returns a valid response.
/// </summary>
public sealed class DaemonLogsTest : IPluginTest<OpenCliPlugin>
{
    private readonly OpenCliConfig _config;

    public DaemonLogsTest(IOptions<OpenCliConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "daemon-logs";
    public string Description => "Verifies GET /logs on the daemon returns a valid response";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "opencli";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var httpClient = new HttpClient
            {
                BaseAddress = new Uri($"http://localhost:{_config.DaemonPort}"),
                Timeout = TimeSpan.FromSeconds(5)
            };
            httpClient.DefaultRequestHeaders.Add("X-OpenCLI", "1");

            var response = await httpClient.GetAsync("/logs", ct);

            if (response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                sw.Stop();
                return new TestResult(true, TestName, PluginName, Category,
                    $"Daemon /logs returned {body.Length} characters", sw.Elapsed, null);
            }

            // 403 = daemon running with CSRF protection (v1.3.1+)
            if (response.StatusCode == System.Net.HttpStatusCode.Forbidden)
            {
                sw.Stop();
                return new TestResult(true, TestName, PluginName, Category,
                    "Daemon /logs endpoint reachable (CSRF-protected)", sw.Elapsed, null);
            }

            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Daemon /logs returned status {response.StatusCode}", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Daemon logs check failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
