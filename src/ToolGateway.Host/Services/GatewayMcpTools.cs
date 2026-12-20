using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Host.Services;

/// <summary>Explicit, read-only MCP surface. Plugin installation and execution stay in the local UI.</summary>
[McpServerToolType]
public sealed class GatewayMcpTools(IPluginManager plugins, InstructionService instructions)
{
    private const int MaxPluginNameLength = 128;
    private const string ListPluginsFirst = "Call gateway_plugins and pass one of the names it returns.";

    [McpServerTool(Name = "gateway_status", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Read ToolGateway status, server UTC time, and registered plugin count. Does not start plugins.")]
    public object GetStatus() => new
    {
        service = "ToolGateway",
        status = "running",
        utc_time = DateTimeOffset.UtcNow.ToString("O"),
        registered_plugins = plugins.GetRegisteredPlugins().Count,
        note = "Registered plugins may be disabled or require additional setup."
    };

    [McpServerTool(Name = "gateway_plugins", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("List registered ToolGateway plugins, whether configuration enables each one, and its lifecycle status (Disabled when configuration disables it). Does not install or execute tools.")]
    public object ListPlugins() => plugins.GetRegisteredPlugins()
        .OrderBy(plugin => plugin.Name)
        .Select(plugin =>
        {
            // A plugin disabled in configuration is never initialized, so its own status stays Unloaded;
            // report Disabled so clients can tell it from a plugin that has not started yet.
            var enabled = plugins.GetPluginConfig(plugin.Name) is not { Enabled: false };
            return new
            {
                plugin.Name, plugin.DisplayName, plugin.Description, enabled,
                status = (enabled ? plugins.GetPluginStatus(plugin.Name) : PluginStatus.Disabled).ToString()
            };
        }).ToArray();

    [McpServerTool(Name = "gateway_instructions", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Read usage instructions for one registered gateway plugin. Instructions describe capabilities; check status before use.")]
    public object GetInstructions([Description("Exact plugin name returned by gateway_plugins.")] string pluginName)
    {
        // Only an McpException's message reaches the client; any other exception becomes a generic tool error.
        if (string.IsNullOrWhiteSpace(pluginName))
            throw new McpException($"pluginName is required. {ListPluginsFirst}");
        if (pluginName.Length > MaxPluginNameLength)
            throw new McpException($"pluginName is longer than {MaxPluginNameLength} characters. {ListPluginsFirst}");
        if (plugins.GetPlugin(pluginName) is null)
            throw new McpException($"No registered plugin is named '{pluginName}'. {ListPluginsFirst}");
        return instructions.GetPluginInstructions(pluginName);
    }
}
