using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Host.Services;

/// <summary>
/// Aggregates documentation instructions from all registered plugins,
/// providing filtered access by plugin name or instruction category.
/// </summary>
public sealed class InstructionService
{
    private readonly PluginManager _pluginManager;

    public InstructionService(IPluginManager pluginManager)
    {
        // We need the concrete type for internal helper access.
        _pluginManager = (PluginManager)pluginManager;
    }

    /// <summary>
    /// Returns all instructions from every registered plugin, flattened into a single list.
    /// </summary>
    public IReadOnlyList<PluginInstruction> GetAllInstructions()
    {
        var all = new List<PluginInstruction>();

        foreach (var plugin in _pluginManager.GetAllPluginInstances())
        {
            var instructions = GetInstructionsFromPlugin(plugin);
            all.AddRange(instructions);
        }

        return all
            .OrderBy(i => i.Category)
            .ThenBy(i => i.Order)
            .ToList()
            .AsReadOnly();
    }

    /// <summary>
    /// Returns instructions for a specific plugin by name.
    /// </summary>
    /// <param name="pluginName">The unique plugin name.</param>
    /// <returns>Instructions for the specified plugin, or an empty list if not found.</returns>
    public IReadOnlyList<PluginInstruction> GetPluginInstructions(string pluginName)
    {
        var plugin = _pluginManager.GetPlugin(pluginName);
        if (plugin is null)
            return Array.Empty<PluginInstruction>();

        return GetInstructionsFromPlugin(plugin)
            .OrderBy(i => i.Category)
            .ThenBy(i => i.Order)
            .ToList()
            .AsReadOnly();
    }

    /// <summary>
    /// Returns instructions matching a specific category across all plugins.
    /// </summary>
    /// <param name="category">The instruction category to filter by.</param>
    public IReadOnlyList<PluginInstruction> GetByCategory(InstructionCategory category)
    {
        return GetAllInstructions()
            .Where(i => i.Category == category)
            .ToList()
            .AsReadOnly();
    }

    /// <summary>
    /// Extracts instructions from a plugin instance using the IPlugin interface via reflection.
    /// The plugin's generic type is erased so we invoke GetInstructions dynamically.
    /// </summary>
    private static IReadOnlyList<PluginInstruction> GetInstructionsFromPlugin(object plugin)
    {
        var method = plugin.GetType().GetMethod("GetInstructions");
        if (method is null)
            return Array.Empty<PluginInstruction>();

        var result = method.Invoke(plugin, null);
        return result as IReadOnlyList<PluginInstruction> ?? Array.Empty<PluginInstruction>();
    }
}
