using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.ResumeMatcherAI.HealthChecks;

/// <summary>
/// Health check that verifies the ZeroRouter API is reachable and responsive.
/// </summary>
public sealed class ZeroRouterConnectivityCheck : IPluginHealthCheck<ResumeMatcherPlugin>
{
    private readonly ResumeMatcherConfig _config;

    public ZeroRouterConnectivityCheck(IOptions<ResumeMatcherConfig> config)
    {
        _config = config.Value;
    }

    public string PluginName => "resume-matcher-ai";
    public string CheckName => "zerorouter-connectivity";
    public HealthCheckCategory Category => HealthCheckCategory.Connectivity;

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var httpClient = new HttpClient
            {
                BaseAddress = new Uri(_config.ZeroRouterUrl.TrimEnd('/')),
                Timeout = TimeSpan.FromSeconds(5)
            };

            var response = await httpClient.GetAsync("/health", cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                return HealthCheckResult.Healthy(
                    $"ZeroRouter is reachable at {_config.ZeroRouterUrl}");
            }

            return HealthCheckResult.Degraded(
                $"ZeroRouter returned status {response.StatusCode} at {_config.ZeroRouterUrl}");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy(
                $"ZeroRouter is not reachable at {_config.ZeroRouterUrl}. " +
                "Ensure ZeroRouter is running and the URL is correct.",
                exception: ex);
        }
    }
}
