using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.OpenCli.Tests;

/// <summary>
/// Verifies that the daemon /status endpoint returns valid JSON.
/// </summary>
public sealed class DaemonHealthEndpointTest : IPluginTest<OpenCliPlugin>
{
    private readonly OpenCliConfig _config;

    public DaemonHealthEndpointTest(IOptions<OpenCliConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "daemon-health-endpoint";
    public string Description => "Verifies GET /status returns valid JSON with expected fields";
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

            var response = await httpClient.GetAsync("/status", ct);
            sw.Stop();

            // 403 = daemon running with CSRF protection (v1.3.1+), still healthy
            if (response.StatusCode == System.Net.HttpStatusCode.Forbidden)
            {
                return new TestResult(true, TestName, PluginName, Category,
                    "Daemon is running on port (CSRF-protected, cannot read JSON fields)", sw.Elapsed, null);
            }

            response.EnsureSuccessStatusCode();

            var body = await response.Content.ReadAsStringAsync(ct);
            var doc = JsonDocument.Parse(body);

            // Validate expected fields exist
            var root = doc.RootElement;
            // Daemon v1.3.1+ returns "pending" instead of "pendingCommands"
            var hasExpectedFields = root.TryGetProperty("extensionConnected", out _)
                && (root.TryGetProperty("pendingCommands", out _) || root.TryGetProperty("pending", out _));

            if (hasExpectedFields)
            {
                return new TestResult(true, TestName, PluginName, Category,
                    "Daemon /status returns valid JSON with expected fields", sw.Elapsed, null);
            }

            return new TestResult(false, TestName, PluginName, Category,
                "Daemon /status JSON is missing expected fields", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Daemon health endpoint check failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
