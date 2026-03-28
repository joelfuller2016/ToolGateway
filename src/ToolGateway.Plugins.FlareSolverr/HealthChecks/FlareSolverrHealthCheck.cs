using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ToolGateway.Plugins.FlareSolverr.HealthChecks;

/// <summary>
/// Health check that verifies the FlareSolverr service is reachable and responsive.
/// </summary>
public sealed class FlareSolverrHealthCheck : IHealthCheck
{
    private readonly FlareSolverrService _service;

    public FlareSolverrHealthCheck(FlareSolverrService service)
    {
        _service = service;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var (isRunning, version, error) = await _service.GetStatusAsync(cancellationToken);

        if (isRunning)
        {
            return HealthCheckResult.Healthy($"FlareSolverr v{version ?? "unknown"} is running");
        }

        return HealthCheckResult.Unhealthy($"FlareSolverr is not reachable: {error}");
    }
}
