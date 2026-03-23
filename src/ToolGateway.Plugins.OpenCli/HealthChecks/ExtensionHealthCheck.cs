using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.OpenCli.HealthChecks;

/// <summary>
/// Health check that verifies the Chrome extension is connected to the OpenCLI daemon.
/// </summary>
public sealed class ExtensionHealthCheck : IPluginHealthCheck<OpenCliPlugin>
{
    private readonly OpenCliConfig _config;

    public ExtensionHealthCheck(IOptions<OpenCliConfig> config)
    {
        _config = config.Value;
    }

    public string PluginName => "opencli";
    public string CheckName => "chrome-extension";
    public HealthCheckCategory Category => HealthCheckCategory.Connectivity;

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var httpClient = new HttpClient
            {
                BaseAddress = new Uri($"http://localhost:{_config.DaemonPort}"),
                Timeout = TimeSpan.FromSeconds(5)
            };
            httpClient.DefaultRequestHeaders.Add("X-OpenCLI", "1");

            var response = await httpClient.GetAsync("/status", cancellationToken);

            // 403 means daemon has CSRF protection (v1.3.1+). We can't read the
            // status JSON, but the daemon IS running. Report extension status as
            // degraded since we can't confirm the connection through CSRF.
            if (response.StatusCode == System.Net.HttpStatusCode.Forbidden)
            {
                return HealthCheckResult.Degraded(
                    "Daemon is CSRF-protected — extension status check requires authenticated access. " +
                    "The Chrome extension handles this automatically when connected.");
            }

            if (!response.IsSuccessStatusCode)
            {
                return HealthCheckResult.Unhealthy(
                    "Cannot check extension status - daemon is not reachable");
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            using var doc = JsonDocument.Parse(json);

            if (doc.RootElement.TryGetProperty("extensionConnected", out var connected) && connected.GetBoolean())
            {
                return HealthCheckResult.Healthy("Chrome extension is connected");
            }

            return HealthCheckResult.Degraded(
                "Chrome extension is not connected. " +
                "Load the extension at chrome://extensions and ensure it is enabled.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy(
                "Failed to check Chrome extension status",
                exception: ex);
        }
    }
}
