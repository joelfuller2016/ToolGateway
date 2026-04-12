using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Contracts;

/// <summary>
/// Abstract base class providing default lifecycle management for gateway plugins.
/// Concrete plugins should inherit from this class and implement
/// <see cref="RegisterRoutes"/> and <see cref="RegisterServices"/>.
/// </summary>
/// <typeparam name="TConfig">
/// The plugin-specific configuration type, which must be a reference type implementing
/// <see cref="IPluginConfig"/> and providing a parameterless constructor for deserialization.
/// </typeparam>
public abstract class PluginBase<TConfig> : IPlugin<TConfig>
    where TConfig : class, IPluginConfig, new()
{
    /// <summary>
    /// Gets the deserialized configuration for this plugin.
    /// Available after <see cref="InitializeAsync"/> completes successfully.
    /// </summary>
    protected TConfig Config { get; private set; } = new();

    /// <summary>
    /// Gets the logger instance for this plugin.
    /// </summary>
    protected ILogger Logger { get; }

    /// <summary>
    /// Initializes a new instance of <see cref="PluginBase{TConfig}"/> with the specified logger.
    /// </summary>
    /// <param name="logger">Logger instance scoped to the concrete plugin type.</param>
    protected PluginBase(ILogger logger)
    {
        Logger = logger;
    }

    /// <inheritdoc />
    public abstract PluginMetadata Metadata { get; }

    /// <inheritdoc />
    public PluginStatus Status { get; protected set; } = PluginStatus.Unloaded;

    /// <summary>
    /// Initializes the plugin by storing the configuration and setting the status to
    /// <see cref="PluginStatus.Ready"/>. Override to add custom initialization logic,
    /// but call <c>base.InitializeAsync</c> to preserve default behavior.
    /// </summary>
    /// <param name="config">The deserialized plugin configuration.</param>
    /// <param name="ct">Cancellation token to abort initialization.</param>
    /// <returns>A task representing the asynchronous initialization operation.</returns>
    public virtual Task InitializeAsync(TConfig config, CancellationToken ct)
    {
        Status = PluginStatus.Initializing;
        Config = config;
        Status = PluginStatus.Ready;
        Logger.LogInformation("Plugin {PluginName} initialized successfully", Metadata.Name);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Shuts down the plugin and sets the status to <see cref="PluginStatus.Disabled"/>.
    /// Override to add custom cleanup logic, but call <c>base.ShutdownAsync</c> to preserve
    /// default behavior.
    /// </summary>
    /// <param name="ct">Cancellation token to abort shutdown.</param>
    /// <returns>A task representing the asynchronous shutdown operation.</returns>
    public virtual Task ShutdownAsync(CancellationToken ct)
    {
        Status = PluginStatus.Disabled;
        Logger.LogInformation("Plugin {PluginName} shut down", Metadata.Name);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public abstract void RegisterRoutes(IEndpointRouteBuilder routes);

    /// <inheritdoc />
    public abstract void RegisterServices(IServiceCollection services);

    /// <summary>
    /// Returns the plugin's documentation instructions. The default implementation
    /// returns an empty list. Override to provide plugin-specific documentation.
    /// </summary>
    /// <returns>An ordered, read-only list of plugin instructions.</returns>
    public virtual IReadOnlyList<PluginInstruction> GetInstructions() => [];

    /// <inheritdoc />
    public virtual string? DashboardUrl => Config.DashboardUrl;

    /// <inheritdoc />
    public virtual bool IsDashboardReachable => false;
}
