using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.OpenCli.HealthChecks;

/// <summary>
/// Health check that verifies the OpenCLI daemon is running and reachable.
/// </summary>
public sealed class DaemonHealthCheck : IPluginHealthCheck<OpenCliPlugin>
{
    private readonly OpenCliConfig _config;

    public DaemonHealthCheck(IOptions<OpenCliConfig> config)
    {
        _config = config.Value;
    }

    public string PluginName => "opencli";
    public string CheckName => "opencli-daemon";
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

            if (response.IsSuccessStatusCode)
            {
                return HealthCheckResult.Healthy(
                    $"Daemon is running on port {_config.DaemonPort}");
            }

            // 403 means daemon is running with CSRF protection (v1.3.1+).
            // The Chrome extension handles auth — daemon is healthy.
            if (response.StatusCode == System.Net.HttpStatusCode.Forbidden)
            {
                return HealthCheckResult.Healthy(
                    $"Daemon is running on port {_config.DaemonPort} (CSRF-protected)");
            }

            return HealthCheckResult.Degraded(
                $"Daemon returned status {response.StatusCode} on port {_config.DaemonPort}");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy(
                $"Daemon is not reachable on port {_config.DaemonPort}. " +
                "Check that the daemon is running with: opencli daemon start",
                exception: ex);
        }
    }
}
