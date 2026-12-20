namespace ToolGateway.Contracts;

/// <summary>
/// Decides whether a plugin's background daemon or container starts with the host. Every plugin hosted service
/// asks this first in <c>ExecuteAsync</c>, before any install, clone, image pull or process start.
/// </summary>
public static class PluginAutoStart
{
    /// <summary>
    /// A daemon starts only for an enabled plugin whose own auto-start flag is set: a disabled plugin
    /// (<see cref="IPluginConfig.Enabled"/>) never starts one, whatever its auto-start flag says.
    /// </summary>
    /// <param name="enabled">The plugin's <see cref="IPluginConfig.Enabled"/> setting.</param>
    /// <param name="autoStart">The plugin's own auto-start flag, such as <c>DaemonAutoStart</c>.</param>
    public static bool ShouldStart(bool enabled, bool autoStart) => enabled && autoStart;
}
