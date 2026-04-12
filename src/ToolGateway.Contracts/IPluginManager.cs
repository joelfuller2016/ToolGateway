using ToolGateway.Contracts.Models;

namespace ToolGateway.Contracts;

/// <summary>
/// Central registry and lifecycle manager for all plugins in the gateway.
/// Provides non-generic access to plugin instances, metadata, and bulk operations.
/// </summary>
public interface IPluginManager
{
    /// <summary>
    /// Gets metadata for all plugins currently registered with the gateway.
    /// </summary>
    /// <returns>A read-only list of <see cref="PluginMetadata"/> for every registered plugin.</returns>
    IReadOnlyList<PluginMetadata> GetRegisteredPlugins();

    /// <summary>
    /// Gets the current lifecycle status of a plugin by name.
    /// </summary>
    /// <param name="name">The unique plugin name.</param>
    /// <returns>The current <see cref="PluginStatus"/> of the specified plugin.</returns>
    PluginStatus GetPluginStatus(string name);

    /// <summary>
    /// Gets a plugin instance by name via the non-generic <see cref="IPlugin"/> interface.
    /// </summary>
    /// <param name="name">The unique plugin name.</param>
    /// <returns>The plugin instance, or <c>null</c> if no plugin with the given name is registered.</returns>
    IPlugin? GetPlugin(string name);

    /// <summary>
    /// Gets a plugin instance by its concrete type.
    /// </summary>
    /// <typeparam name="T">The concrete plugin type to retrieve. Must be a reference type.</typeparam>
    /// <returns>The plugin instance, or <c>null</c> if no plugin of that type is registered.</returns>
    T? GetPlugin<T>() where T : class;

    /// <summary>
    /// Gets the configuration object for a plugin by name.
    /// </summary>
    /// <param name="name">The unique plugin name.</param>
    /// <returns>The config object, or <c>null</c> if not found.</returns>
    IPluginConfig? GetPluginConfig(string name);

    /// <summary>
    /// Initializes all registered and enabled plugins in dependency order.
    /// </summary>
    /// <param name="ct">Cancellation token to abort initialization.</param>
    /// <returns>A task representing the asynchronous bulk initialization operation.</returns>
    Task InitializeAllAsync(CancellationToken ct);

    /// <summary>
    /// Gracefully shuts down all running plugins.
    /// </summary>
    /// <param name="ct">Cancellation token to abort shutdown.</param>
    /// <returns>A task representing the asynchronous bulk shutdown operation.</returns>
    Task ShutdownAllAsync(CancellationToken ct);
}
