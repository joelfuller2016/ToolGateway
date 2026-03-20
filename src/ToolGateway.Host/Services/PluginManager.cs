using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Host.Services;

/// <summary>
/// Central registry and lifecycle manager for all plugins in the gateway.
/// Thread-safe via <see cref="ConcurrentDictionary{TKey,TValue}"/>.
/// </summary>
public sealed class PluginManager : IPluginManager
{
    private readonly IServiceProvider _services;
    private readonly ILogger<PluginManager> _logger;

    /// <summary>
    /// Each entry stores the plugin instance (as object, since concrete generic type varies),
    /// the config instance, the metadata, and a typed initializer delegate.
    /// </summary>
    private readonly ConcurrentDictionary<string, PluginRegistration> _plugins = new(StringComparer.OrdinalIgnoreCase);

    public PluginManager(IServiceProvider services, ILogger<PluginManager> logger)
    {
        _services = services;
        _logger = logger;
    }

    /// <summary>
    /// Registers a plugin with its configuration. Does not initialize it.
    /// </summary>
    public Task RegisterPlugin<TConfig>(IPlugin<TConfig> plugin, TConfig config)
        where TConfig : class, IPluginConfig, new()
    {
        var name = plugin.Metadata.Name;

        var registration = new PluginRegistration(
            Plugin: plugin,
            Config: config,
            Metadata: plugin.Metadata,
            Initializer: ct => plugin.InitializeAsync(config, ct),
            Shutdown: ct => plugin.ShutdownAsync(ct));

        if (!_plugins.TryAdd(name, registration))
        {
            _logger.LogWarning("Plugin {PluginName} is already registered; skipping duplicate registration", name);
            return Task.CompletedTask;
        }

        _logger.LogInformation("Plugin {PluginName} registered (enabled: {Enabled})", name, config.Enabled);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public IReadOnlyList<PluginMetadata> GetRegisteredPlugins()
    {
        return _plugins.Values
            .Select(r => r.Metadata)
            .ToList()
            .AsReadOnly();
    }

    /// <inheritdoc />
    public PluginStatus GetPluginStatus(string name)
    {
        if (_plugins.TryGetValue(name, out var reg))
        {
            return GetStatusFromPlugin(reg.Plugin);
        }

        _logger.LogWarning("Attempted to get status for unknown plugin: {PluginName}", name);
        return PluginStatus.Unloaded;
    }

    /// <inheritdoc />
    public object? GetPlugin(string name)
    {
        return _plugins.TryGetValue(name, out var reg) ? reg.Plugin : null;
    }

    /// <inheritdoc />
    public T? GetPlugin<T>() where T : class
    {
        return _plugins.Values
            .Select(r => r.Plugin)
            .OfType<T>()
            .FirstOrDefault();
    }

    /// <inheritdoc />
    public async Task InitializeAllAsync(CancellationToken ct)
    {
        _logger.LogInformation("Initializing {Count} registered plugin(s)", _plugins.Count);

        foreach (var (name, registration) in _plugins)
        {
            if (registration.Config is IPluginConfig cfg && !cfg.Enabled)
            {
                _logger.LogInformation("Skipping disabled plugin: {PluginName}", name);
                continue;
            }

            try
            {
                _logger.LogInformation("Initializing plugin: {PluginName}", name);
                await registration.Initializer(ct);
                _logger.LogInformation("Plugin {PluginName} initialized successfully (status: {Status})",
                    name, GetStatusFromPlugin(registration.Plugin));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                _logger.LogWarning("Plugin initialization cancelled for {PluginName}", name);
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to initialize plugin {PluginName}", name);
                // Continue initializing remaining plugins; one failure should not block others.
            }
        }
    }

    /// <inheritdoc />
    public async Task ShutdownAllAsync(CancellationToken ct)
    {
        _logger.LogInformation("Shutting down {Count} registered plugin(s)", _plugins.Count);

        foreach (var (name, registration) in _plugins)
        {
            try
            {
                _logger.LogInformation("Shutting down plugin: {PluginName}", name);
                await registration.Shutdown(ct);
                _logger.LogInformation("Plugin {PluginName} shut down successfully", name);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                _logger.LogWarning("Plugin shutdown cancelled for {PluginName}", name);
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to shut down plugin {PluginName}", name);
            }
        }
    }

    /// <summary>
    /// Returns the list of all registered plugin instances (untyped).
    /// Used by <see cref="InstructionService"/> and other internal services.
    /// </summary>
    internal IEnumerable<object> GetAllPluginInstances() =>
        _plugins.Values.Select(r => r.Plugin);

    /// <summary>
    /// Returns the config object for a given plugin name.
    /// </summary>
    internal object? GetPluginConfig(string name) =>
        _plugins.TryGetValue(name, out var reg) ? reg.Config : null;

    private static PluginStatus GetStatusFromPlugin(object plugin)
    {
        // All plugins implement IPlugin<TConfig> which has a Status property.
        // We access it through reflection since the generic type is erased here.
        var statusProp = plugin.GetType().GetProperty("Status");
        if (statusProp is not null && statusProp.PropertyType == typeof(PluginStatus))
        {
            return (PluginStatus)statusProp.GetValue(plugin)!;
        }

        return PluginStatus.Unloaded;
    }

    private sealed record PluginRegistration(
        object Plugin,
        object Config,
        PluginMetadata Metadata,
        Func<CancellationToken, Task> Initializer,
        Func<CancellationToken, Task> Shutdown);
}
