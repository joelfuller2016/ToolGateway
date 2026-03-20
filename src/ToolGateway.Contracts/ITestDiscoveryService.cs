using ToolGateway.Contracts.Models;

namespace ToolGateway.Contracts;

/// <summary>
/// Discovers and catalogs all plugin tests registered in the gateway,
/// providing both global and plugin-specific test enumeration.
/// </summary>
public interface ITestDiscoveryService
{
    /// <summary>
    /// Discovers all tests across every registered plugin, grouped by plugin name.
    /// </summary>
    /// <returns>
    /// A read-only dictionary keyed by plugin name, with each value containing
    /// the plugin's tests organized by <see cref="TestCategory"/>.
    /// </returns>
    IReadOnlyDictionary<string, PluginTestGroup> DiscoverTests();

    /// <summary>
    /// Discovers all tests targeting a specific plugin type.
    /// </summary>
    /// <typeparam name="TPlugin">The plugin type to discover tests for. Must be a reference type.</typeparam>
    /// <returns>A read-only list of tests registered for the specified plugin type.</returns>
    IReadOnlyList<IPluginTest<TPlugin>> DiscoverTestsFor<TPlugin>() where TPlugin : class;
}
