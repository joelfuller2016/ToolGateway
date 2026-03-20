namespace ToolGateway.Contracts.Models;

/// <summary>
/// Immutable metadata describing a plugin registered with the gateway.
/// </summary>
/// <param name="Name">Unique identifier for the plugin, used for registration and lookup.</param>
/// <param name="DisplayName">Human-readable display name shown in dashboards and documentation.</param>
/// <param name="Description">Brief description of the plugin's purpose and capabilities.</param>
/// <param name="Version">Semantic version string for the plugin (e.g., "1.0.0").</param>
/// <param name="RepositoryUrl">Optional URL to the plugin's source code repository.</param>
/// <param name="Author">Optional name or identifier of the plugin author.</param>
/// <param name="Tags">Read-only list of tags for categorization and discovery.</param>
public sealed record PluginMetadata(
    string Name,
    string DisplayName,
    string Description,
    string Version,
    string? RepositoryUrl,
    string? Author,
    IReadOnlyList<string> Tags);
