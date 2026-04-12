using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobOps.HealthChecks;

/// <summary>
/// Health check that verifies the job-ops Docker container is running and its /health endpoint responds.
/// </summary>
public sealed class JobOpsContainerHealthCheck : IPluginHealthCheck<JobOpsPlugin>
{
    private readonly JobOpsConfig _config;

    public JobOpsContainerHealthCheck(IOptions<JobOpsConfig> config)
    {
        _config = config.Value;
    }

    public string PluginName => "jobops";
    public string CheckName => "jobops-container";
    public HealthCheckCategory Category => HealthCheckCategory.Connectivity;

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var httpClient = new HttpClient
            {
                BaseAddress = new Uri($"http://localhost:{_config.HostPort}"),
                Timeout = TimeSpan.FromSeconds(5)
            };

            var response = await httpClient.GetAsync("/health", cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                return HealthCheckResult.Healthy(
                    $"JobOps container is running on port {_config.HostPort}");
            }

            return HealthCheckResult.Degraded(
                $"JobOps container returned status {response.StatusCode} on port {_config.HostPort}");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy(
                $"JobOps container is not reachable on port {_config.HostPort}. " +
                "Check that Docker is running and the container is started with: GET /api/jobops/status",
                exception: ex);
        }
    }
}
