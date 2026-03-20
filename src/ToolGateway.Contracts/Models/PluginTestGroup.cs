namespace ToolGateway.Contracts.Models;

/// <summary>
/// Groups all discovered tests for a single plugin, organized by <see cref="TestCategory"/>.
/// </summary>
/// <param name="PluginName">Name of the plugin these tests belong to.</param>
/// <param name="TestsByCategory">Tests organized by their category for structured execution and reporting.</param>
public sealed record PluginTestGroup(
    string PluginName,
    IReadOnlyDictionary<TestCategory, IReadOnlyList<string>> TestsByCategory);
