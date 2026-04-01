using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ToolGateway.Plugins.AiCounsel.HealthChecks;

/// <summary>
/// Health check verifying ai-counsel installation and ZeroRouter connectivity.
/// </summary>
public sealed class AiCounselHealthCheck : IHealthCheck
{
    private readonly AiCounselService _service;

    public AiCounselHealthCheck(AiCounselService service) => _service = service;

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken ct = default)
    {
        var installed = _service.IsInstalled();
        if (!installed)
            return HealthCheckResult.Unhealthy("ai-counsel not installed");

        var zeroRouterUp = await _service.IsZeroRouterAvailableAsync(ct);
        if (!zeroRouterUp)
            return HealthCheckResult.Degraded("ZeroRouter unavailable — deliberation models offline");

        return HealthCheckResult.Healthy("ai-counsel ready");
    }
}
