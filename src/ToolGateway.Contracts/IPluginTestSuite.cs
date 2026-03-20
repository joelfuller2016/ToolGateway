namespace ToolGateway.Contracts;

/// <summary>
/// Aggregates all <see cref="IPluginTest{TPlugin}"/> instances for a specific plugin,
/// providing a single collection point for test discovery and execution.
/// </summary>
/// <typeparam name="TPlugin">The plugin type this test suite covers. Must be a reference type.</typeparam>
public interface IPluginTestSuite<TPlugin> where TPlugin : class
{
    /// <summary>
    /// Gets the complete, read-only list of tests available for the plugin.
    /// </summary>
    IReadOnlyList<IPluginTest<TPlugin>> Tests { get; }
}
