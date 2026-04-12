namespace ToolGateway.Contracts;

/// <summary>
/// Base configuration contract that all plugin configurations must implement.
/// Provides common settings shared across every plugin in the gateway.
/// </summary>
public interface IPluginConfig
{
    /// <summary>
    /// Gets or sets whether the plugin is enabled. Disabled plugins are not initialized or routed.
    /// </summary>
    bool Enabled { get; set; }

    /// <summary>
    /// Gets or sets the optional URL to the plugin's source code repository.
    /// </summary>
    string? RepositoryUrl { get; set; }

    /// <summary>
    /// Gets or sets the optional local filesystem path where the plugin is installed.
    /// </summary>
    string? LocalPath { get; set; }

    /// <summary>
    /// Gets or sets the optional version constraint for the plugin.
    /// </summary>
    string? Version { get; set; }

    /// <summary>
    /// Gets or sets an optional shell command to run after git clone/pull (e.g. "npm install --production").
    /// Null or empty to skip.
    /// </summary>
    string? PostInstallCommand { get; set; }

    /// <summary>
    /// Gets or sets an optional URL to the plugin's web dashboard/UI.
    /// When set, the plugin management page shows an "Open UI" button.
    /// Null or empty if the plugin has no web interface.
    /// </summary>
    string? DashboardUrl { get => null; set { } }
}
