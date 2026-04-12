using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Contracts;

/// <summary>
/// Non-generic plugin interface providing compile-time access to common members
/// without requiring knowledge of the plugin's configuration type.
/// </summary>
public interface IPlugin
{
    /// <summary>
    /// Gets the immutable metadata describing this plugin.
    /// </summary>
    PluginMetadata Metadata { get; }

    /// <summary>
    /// Gets the current lifecycle status of the plugin.
    /// </summary>
    PluginStatus Status { get; }

    /// <summary>
    /// Registers the plugin's HTTP endpoints with the ASP.NET Core routing system.
    /// </summary>
    /// <param name="routes">The endpoint route builder to register routes with.</param>
    void RegisterRoutes(IEndpointRouteBuilder routes);

    /// <summary>
    /// Returns the plugin's documentation instructions for display in the gateway dashboard.
    /// </summary>
    /// <returns>An ordered, read-only list of plugin instructions.</returns>
    IReadOnlyList<PluginInstruction> GetInstructions();

    /// <summary>
    /// Gets the URL to the plugin's web dashboard/UI, or null if no UI is available.
    /// Computed dynamically from the plugin's running state and configuration.
    /// </summary>
    string? DashboardUrl => null;

    /// <summary>
    /// Whether the plugin's UI is currently reachable.
    /// Used to show/hide the Open UI button and indicate health status.
    /// </summary>
    bool IsDashboardReachable => false;
}

/// <summary>
/// Core contract for a gateway plugin, parameterized by its strongly-typed configuration.
/// Plugins register their routes, services, and documentation through this interface.
/// </summary>
/// <typeparam name="TConfig">
/// The plugin-specific configuration type, which must be a reference type implementing
/// <see cref="IPluginConfig"/> and providing a parameterless constructor for deserialization.
/// </typeparam>
public interface IPlugin<TConfig> : IPlugin where TConfig : class, IPluginConfig, new()
{
    /// <summary>
    /// Initializes the plugin with the provided configuration.
    /// Implementations should validate the configuration and prepare internal state.
    /// </summary>
    /// <param name="config">The deserialized plugin configuration.</param>
    /// <param name="ct">Cancellation token to abort initialization.</param>
    /// <returns>A task representing the asynchronous initialization operation.</returns>
    Task InitializeAsync(TConfig config, CancellationToken ct);

    /// <summary>
    /// Gracefully shuts down the plugin, releasing resources and connections.
    /// </summary>
    /// <param name="ct">Cancellation token to abort shutdown.</param>
    /// <returns>A task representing the asynchronous shutdown operation.</returns>
    Task ShutdownAsync(CancellationToken ct);

    /// <summary>
    /// Registers the plugin's services with the dependency injection container.
    /// </summary>
    /// <param name="services">The service collection to register services with.</param>
    void RegisterServices(IServiceCollection services);

    /// <summary>
    /// Gets the <see cref="Type"/> of the plugin's configuration class.
    /// Defaults to <c>typeof(TConfig)</c> and typically does not need to be overridden.
    /// </summary>
    Type ConfigType => typeof(TConfig);
}
