namespace ToolGateway.Host.Data;

/// <summary>
/// Persistent storage entity for a locally registered application.
/// Tracks local apps, their git repos, launch commands, and sync state.
/// </summary>
public sealed class LocalAppEntity
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string LocalPath { get; set; } = string.Empty;
    public string? GitRemoteUrl { get; set; }
    public string? GitBranch { get; set; }
    public string? LaunchCommand { get; set; }
    public string? AppType { get; set; }
    public int? Port { get; set; }
    public bool IsEnabled { get; set; } = true;
    public DateTime? LastSynced { get; set; }
    public DateTime? LastLaunched { get; set; }
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
}
