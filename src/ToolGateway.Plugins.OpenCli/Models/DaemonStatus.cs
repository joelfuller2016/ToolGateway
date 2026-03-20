namespace ToolGateway.Plugins.OpenCli.Models;

/// <summary>
/// Status snapshot of the OpenCLI daemon process.
/// </summary>
/// <param name="IsRunning">Whether the daemon process is currently active.</param>
/// <param name="ExtensionConnected">Whether the Chrome extension has an active WebSocket connection.</param>
/// <param name="PendingCommands">Number of commands currently queued for execution.</param>
/// <param name="Port">TCP port the daemon is listening on.</param>
/// <param name="ProcessId">OS process identifier when the daemon is running.</param>
/// <param name="Uptime">Elapsed time since the daemon started.</param>
public sealed record DaemonStatus(
    bool IsRunning,
    bool ExtensionConnected,
    int PendingCommands,
    int Port,
    int? ProcessId,
    TimeSpan? Uptime);
