using Microsoft.Extensions.Diagnostics.HealthChecks;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.HealthChecks;

/// <summary>Reports whether every configured MCP server can list its tools.</summary>
public sealed class McpServersHealthCheck : IPluginHealthCheck<ToolAgentPlugin>
{
    private readonly ToolRegistry _registry;

    /// <summary>Creates the health check.</summary>
    public McpServersHealthCheck(ToolRegistry registry) => _registry = registry;

    /// <inheritdoc />
    public string PluginName => ToolAgentPlugin.PluginName;

    /// <inheritdoc />
    public string CheckName => "mcp-servers";

    /// <inheritdoc />
    public HealthCheckCategory Category => HealthCheckCategory.Connectivity;

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var catalog = await _registry.GetCatalogAsync(false, cancellationToken).ConfigureAwait(false);
            if (catalog.Sources.Count == 0)
                return HealthCheckResult.Healthy("No MCP servers configured.");

            var failed = catalog.Sources.Where(s => !s.Healthy).Select(s => s.Name).ToList();
            var summary = $"{catalog.Tools.Count} tool(s) from {catalog.Sources.Count - failed.Count}/{catalog.Sources.Count} server(s)";

            return failed.Count == 0
                ? HealthCheckResult.Healthy(summary)
                : HealthCheckResult.Degraded($"{summary}; unavailable: {string.Join(", ", failed)}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("Failed to build the tool catalog.", ex);
        }
    }
}
