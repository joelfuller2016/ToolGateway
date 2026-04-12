using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.RxResume.HealthChecks;

public sealed class RxResumeAppHealthCheck : IPluginHealthCheck<RxResumePlugin>
{
    private readonly RxResumeConfig _config;

    public RxResumeAppHealthCheck(IOptions<RxResumeConfig> config) => _config = config.Value;

    public string PluginName => "rxresume";
    public string CheckName => "rxresume-app";
    public HealthCheckCategory Category => HealthCheckCategory.Connectivity;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try
        {
            using var http = new HttpClient
            {
                BaseAddress = new Uri($"http://localhost:{_config.HostPort}"),
                Timeout = TimeSpan.FromSeconds(5)
            };
            var response = await http.GetAsync("/api/health", ct);
            return response.IsSuccessStatusCode
                ? HealthCheckResult.Healthy($"RxResume app healthy on port {_config.HostPort}")
                : HealthCheckResult.Degraded($"RxResume returned {response.StatusCode}");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy($"RxResume not reachable on port {_config.HostPort}", exception: ex);
        }
    }
}
