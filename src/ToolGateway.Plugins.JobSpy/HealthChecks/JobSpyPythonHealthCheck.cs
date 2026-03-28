using CliWrap;
using CliWrap.Buffered;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobSpy.HealthChecks;

/// <summary>
/// Health check that verifies Python is installed and accessible on the system.
/// </summary>
public sealed class JobSpyPythonHealthCheck : IPluginHealthCheck<JobSpyPlugin>
{
    public string PluginName => "jobspy";
    public string CheckName => "python-runtime";
    public HealthCheckCategory Category => HealthCheckCategory.Dependencies;

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await Cli.Wrap("python")
                .WithArguments(["--version"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(cancellationToken);

            if (result.ExitCode == 0)
            {
                var version = result.StandardOutput.Trim();
                return HealthCheckResult.Healthy($"{version} found");
            }

            return HealthCheckResult.Unhealthy(
                "Python not found. Install from https://www.python.org/ (v3.10+ required)");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy(
                "Failed to detect Python. Install from https://www.python.org/ (v3.10+ required)",
                exception: ex);
        }
    }
}
