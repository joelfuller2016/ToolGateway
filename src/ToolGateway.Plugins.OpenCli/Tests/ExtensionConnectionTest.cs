using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.OpenCli.Tests;

/// <summary>
/// Checks whether the Chrome extension is connected to the daemon.
/// </summary>
public sealed class ExtensionConnectionTest : IPluginTest<OpenCliPlugin>
{
    private readonly OpenCliConfig _config;

    public ExtensionConnectionTest(IOptions<OpenCliConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "extension-connection";
    public string Description => "Checks the extensionConnected field from the daemon /status endpoint";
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

            var response = await httpClient.GetAsync("/status", ct);
            response.EnsureSuccessStatusCode();

            var body = await response.Content.ReadAsStringAsync(ct);
            var doc = JsonDocument.Parse(body);
            sw.Stop();

            if (!doc.RootElement.TryGetProperty("extensionConnected", out var connected))
            {
                return new TestResult(false, TestName, PluginName, Category,
                    "Daemon /status response missing 'extensionConnected' field - daemon may be outdated",
                    sw.Elapsed, null);
            }

            if (connected.GetBoolean())
            {
                return new TestResult(true, TestName, PluginName, Category,
                    "Chrome extension is connected to the daemon", sw.Elapsed, null);
            }

            return new TestResult(false, TestName, PluginName, Category,
                "Chrome extension is not connected. Load it in chrome://extensions and refresh",
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Extension connection check failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
