using CliWrap;
using CliWrap.Buffered;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.OpenCli.HealthChecks;

/// <summary>
/// Health check that verifies Node.js is installed and accessible on the system.
/// </summary>
public sealed class NodeHealthCheck : IPluginHealthCheck<OpenCliPlugin>
{
    public string PluginName => "opencli";
    public string CheckName => "node-runtime";
    public HealthCheckCategory Category => HealthCheckCategory.Dependencies;

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await Cli.Wrap("cmd.exe")
                .WithArguments(["/c", "node --version"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(cancellationToken);

            if (result.ExitCode == 0)
            {
                var version = result.StandardOutput.Trim();
                return HealthCheckResult.Healthy($"Node.js {version} found");
            }

            return HealthCheckResult.Unhealthy(
                "Node.js not found. Install from https://nodejs.org/ (v18+ required)");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy(
                "Failed to detect Node.js. Install from https://nodejs.org/ (v18+ required)",
                exception: ex);
        }
    }
}
