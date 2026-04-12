using CliWrap;
using CliWrap.Buffered;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobOps.HealthChecks;

/// <summary>
/// Health check that verifies Docker is available on the system.
/// </summary>
public sealed class JobOpsDockerHealthCheck : IPluginHealthCheck<JobOpsPlugin>
{
    public string PluginName => "jobops";
    public string CheckName => "jobops-docker";
    public HealthCheckCategory Category => HealthCheckCategory.Dependencies;

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await Cli.Wrap("docker")
                .WithArguments(["info", "--format", "{{.ServerVersion}}"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(cancellationToken);

            if (result.ExitCode == 0)
            {
                return HealthCheckResult.Healthy(
                    $"Docker available (version {result.StandardOutput.Trim()})");
            }

            return HealthCheckResult.Unhealthy(
                "Docker daemon not responding. Start Docker Desktop or the Docker service.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy(
                "Docker is not installed or not on PATH.",
                exception: ex);
        }
    }
}
