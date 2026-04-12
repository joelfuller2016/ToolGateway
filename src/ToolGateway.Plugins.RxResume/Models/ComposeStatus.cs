namespace ToolGateway.Plugins.RxResume.Models;

/// <summary>
/// Status of the RxResume Docker Compose stack.
/// </summary>
public sealed record ComposeStatus(
    bool IsRunning,
    int HostPort,
    int ContainerCount,
    string? AppContainerState,
    string? Error);
