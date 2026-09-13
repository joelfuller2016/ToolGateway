using Microsoft.Extensions.Diagnostics.HealthChecks;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.HealthChecks;

/// <summary>Reports whether the configured MCP servers can list their tools.</summary>
/// <remarks>
/// Healthy when every server lists its tools (or none are configured), Degraded when some fail,
/// Unhealthy when all fail. The check never contacts MCP servers unless the plugin is ready, so a
/// disabled or misconfigured plugin does not launch server processes from health probes.
/// </remarks>
public sealed class McpServersHealthCheck : IPluginHealthCheck<ToolAgentPlugin>
{
    private readonly ToolRegistry _registry;
    private readonly ToolAgentPlugin _plugin;

    /// <summary>Creates the health check.</summary>
    public McpServersHealthCheck(ToolRegistry registry, ToolAgentPlugin plugin)
    {
        _registry = registry;
        _plugin = plugin;
    }

    /// <inheritdoc />
    public string PluginName => ToolAgentPlugin.PluginName;

    /// <inheritdoc />
    public string CheckName => "mcp-servers";

    /// <inheritdoc />
    public HealthCheckCategory Category => HealthCheckCategory.Connectivity;

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (_plugin.Status != PluginStatus.Ready)
        {
            return _plugin.Status == PluginStatus.Error
                ? HealthCheckResult.Unhealthy("Tool Agent plugin failed to initialize; MCP servers were not contacted.")
                : HealthCheckResult.Healthy($"Tool Agent plugin is {_plugin.Status}; MCP servers were not contacted.");
        }

        try
        {
            var catalog = await _registry.GetCatalogAsync(false, cancellationToken).ConfigureAwait(false);
            return Evaluate(catalog);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("Failed to build the tool catalog.", ex);
        }
    }

    /// <summary>Maps catalog source status to a health result.</summary>
    internal static HealthCheckResult Evaluate(ToolCatalog catalog)
    {
        if (catalog.Sources.Count == 0)
            return HealthCheckResult.Healthy("No MCP servers configured.");

        var failed = catalog.Sources.Where(s => !s.Healthy).Select(s => s.Name).ToList();
        var summary = $"{catalog.Tools.Count} tool(s) from {catalog.Sources.Count - failed.Count}/{catalog.Sources.Count} server(s)";

        if (failed.Count == 0)
            return HealthCheckResult.Healthy(summary);

        return failed.Count == catalog.Sources.Count
            ? HealthCheckResult.Unhealthy($"No MCP server is available; unavailable: {string.Join(", ", failed)}")
            : HealthCheckResult.Degraded($"{summary}; unavailable: {string.Join(", ", failed)}");
    }
}
