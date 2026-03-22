using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Host.Services;

/// <summary>
/// Aggregates documentation instructions from all registered plugins and the proxy gateway,
/// providing filtered access by plugin name or instruction category.
/// </summary>
public sealed class InstructionService
{
    private readonly PluginManager _pluginManager;

    public InstructionService(PluginManager pluginManager)
    {
        _pluginManager = pluginManager;
    }

    /// <summary>
    /// Returns all instructions from every registered plugin and the proxy gateway,
    /// flattened into a single list.
    /// </summary>
    public IReadOnlyList<PluginInstruction> GetAllInstructions()
    {
        var all = new List<PluginInstruction>();

        foreach (var plugin in _pluginManager.GetAllPluginInstances())
        {
            all.AddRange(plugin.GetInstructions());
        }

        // Include proxy gateway instructions
        all.AddRange(ProxyInstructions.GetAll());

        return all
            .OrderBy(i => i.Category)
            .ThenBy(i => i.Order)
            .ToList()
            .AsReadOnly();
    }

    /// <summary>
    /// Returns instructions for a specific plugin by name.
    /// Supports "proxy" as a special name to return proxy gateway instructions.
    /// </summary>
    /// <param name="pluginName">The unique plugin name, or "proxy" for proxy instructions.</param>
    /// <returns>Instructions for the specified plugin, or an empty list if not found.</returns>
    public IReadOnlyList<PluginInstruction> GetPluginInstructions(string pluginName)
    {
        if (pluginName.Equals("proxy", StringComparison.OrdinalIgnoreCase))
        {
            return ProxyInstructions.GetAll()
                .OrderBy(i => i.Category)
                .ThenBy(i => i.Order)
                .ToList()
                .AsReadOnly();
        }

        var plugin = _pluginManager.GetPlugin(pluginName);
        if (plugin is null)
            return Array.Empty<PluginInstruction>();

        return plugin.GetInstructions()
            .OrderBy(i => i.Category)
            .ThenBy(i => i.Order)
            .ToList()
            .AsReadOnly();
    }

    /// <summary>
    /// Returns instructions matching a specific category across all plugins and proxy.
    /// </summary>
    /// <param name="category">The instruction category to filter by.</param>
    public IReadOnlyList<PluginInstruction> GetByCategory(InstructionCategory category)
    {
        return GetAllInstructions()
            .Where(i => i.Category == category)
            .ToList()
            .AsReadOnly();
    }
}
