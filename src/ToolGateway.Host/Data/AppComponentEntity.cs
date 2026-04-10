namespace ToolGateway.Host.Data;

/// <summary>
/// A launchable component of a local app (e.g., backend, frontend, worker).
/// Each app can have multiple components that launch together.
/// </summary>
public sealed class AppComponentEntity
{
    public int Id { get; set; }
    public int LocalAppId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string LaunchCommand { get; set; } = string.Empty;
    public string? WorkingDirectory { get; set; }
    public int? Port { get; set; }
    public int Order { get; set; }
    public bool IsEnabled { get; set; } = true;
}
