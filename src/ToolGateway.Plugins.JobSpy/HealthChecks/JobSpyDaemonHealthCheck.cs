using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobSpy.HealthChecks;

/// <summary>
/// Health check that verifies the JobSpy daemon is running and reachable via its /health endpoint.
/// </summary>
public sealed class JobSpyDaemonHealthCheck : IPluginHealthCheck<JobSpyPlugin>
{
    private readonly JobSpyConfig _config;

    public JobSpyDaemonHealthCheck(IOptions<JobSpyConfig> config)
    {
        _config = config.Value;
    }

    public string PluginName => "jobspy";
    public string CheckName => "jobspy-daemon";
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

            var response = await httpClient.GetAsync("/health", cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                return HealthCheckResult.Healthy(
                    $"JobSpy daemon is running on port {_config.DaemonPort}");
            }

            return HealthCheckResult.Degraded(
                $"JobSpy daemon returned status {response.StatusCode} on port {_config.DaemonPort}");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy(
                $"JobSpy daemon is not reachable on port {_config.DaemonPort}. " +
                "Check that the daemon is running with: GET /api/jobspy/status",
                exception: ex);
        }
    }
}
