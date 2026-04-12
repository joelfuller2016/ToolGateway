using CliWrap;
using CliWrap.Buffered;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.RxResume.HealthChecks;

public sealed class RxResumeDockerHealthCheck : IPluginHealthCheck<RxResumePlugin>
{
    public string PluginName => "rxresume";
    public string CheckName => "rxresume-docker";
    public HealthCheckCategory Category => HealthCheckCategory.Dependencies;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try
        {
            var result = await Cli.Wrap("docker")
                .WithArguments(["compose", "version"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            return result.ExitCode == 0
                ? HealthCheckResult.Healthy($"Docker Compose available ({result.StandardOutput.Trim()})")
                : HealthCheckResult.Unhealthy("Docker Compose not responding");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("Docker Compose not installed", exception: ex);
        }
    }
}
