using Microsoft.Extensions.Diagnostics.HealthChecks;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Contracts;

/// <summary>
/// A categorized health check scoped to a specific plugin type.
/// Extends ASP.NET Core's <see cref="IHealthCheck"/> with plugin-aware metadata.
/// </summary>
/// <typeparam name="TPlugin">The plugin type this health check monitors. Must be a reference type.</typeparam>
public interface IPluginHealthCheck<TPlugin> : IHealthCheck
    where TPlugin : class
{
    /// <summary>
    /// Gets the name of the plugin this health check monitors.
    /// </summary>
    string PluginName { get; }

    /// <summary>
    /// Gets the descriptive name of this specific health check.
    /// </summary>
    string CheckName { get; }

    /// <summary>
    /// Gets the category classifying the type of health check being performed.
    /// </summary>
    HealthCheckCategory Category { get; }
}
