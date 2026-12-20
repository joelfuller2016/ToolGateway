using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.HealthChecks;

/// <summary>Reports whether the configured MCP servers can list their tools.</summary>
/// <remarks>
/// Healthy when every server lists its tools (or none are configured), Degraded when some fail,
/// Unhealthy when all fail. The check never contacts MCP servers unless the plugin is ready, so a
/// disabled or misconfigured plugin does not launch server processes from health probes. It waits for
/// the catalog at most <see cref="ToolAgentConfig.HealthCheckTimeoutSeconds"/>, not the much longer
/// tool-call timeout, and then reports the servers that have not answered; the listing carries on and
/// later probes read its result from the catalog.
/// </remarks>
public sealed class McpServersHealthCheck : IPluginHealthCheck<ToolAgentPlugin>
{
    private readonly ToolRegistry _registry;
    private readonly ToolAgentPlugin _plugin;
    private readonly ToolAgentConfig _config;

    /// <summary>Creates the health check.</summary>
    public McpServersHealthCheck(ToolRegistry registry, ToolAgentPlugin plugin, IOptions<ToolAgentConfig> config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _registry = registry;
        _plugin = plugin;
        _config = config.Value;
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

        var timeout = TimeSpan.FromSeconds(_config.HealthCheckTimeoutSeconds);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            var catalog = await _registry.GetCatalogAsync(false, deadline.Token).ConfigureAwait(false);
            return Evaluate(catalog);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return NotReady(_registry.GetListingProgress(), timeout);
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

    /// <summary>
    /// The result when the catalog was not ready within <paramref name="timeout"/>: Unhealthy when no server has listed
    /// its tools (a server that failed is not available, even though it answered), Degraded when some have, naming the
    /// servers that are still listing and those that failed.
    /// </summary>
    internal static HealthCheckResult NotReady(ToolRegistry.ListingProgress progress, TimeSpan timeout)
    {
        var within = $"within {timeout.TotalSeconds:0.#}s";
        if (progress.Pending.Count == 0 && progress.Failed.Count == 0)
            return HealthCheckResult.Degraded($"The tool catalog was not ready {within}.");

        var problems = new List<string>();
        if (progress.Pending.Count > 0)
            problems.Add($"not answering: {string.Join(", ", progress.Pending)}");
        if (progress.Failed.Count > 0)
            problems.Add($"failed: {string.Join(", ", progress.Failed)}");
        var detail = string.Join("; ", problems);
        var total = progress.Listed.Count + progress.Failed.Count + progress.Pending.Count;

        return progress.Listed.Count == 0
            ? HealthCheckResult.Unhealthy($"No MCP server listed its tools {within}; {detail}")
            : HealthCheckResult.Degraded($"{progress.Listed.Count}/{total} MCP server(s) listed their tools {within}; {detail}");
    }
}
