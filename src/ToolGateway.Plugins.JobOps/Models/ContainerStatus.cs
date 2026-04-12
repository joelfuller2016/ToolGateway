namespace ToolGateway.Plugins.JobOps.Models;

/// <summary>
/// Status of the job-ops Docker container.
/// </summary>
public sealed record ContainerStatus(
    bool IsRunning,
    int HostPort,
    string? ContainerId,
    string? ImageVersion,
    string? ContainerState);
