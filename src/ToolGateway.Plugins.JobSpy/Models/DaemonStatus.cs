namespace ToolGateway.Plugins.JobSpy.Models;

/// <summary>
/// Status snapshot of the JobSpy daemon process.
/// </summary>
/// <param name="IsRunning">Whether the daemon process is currently active.</param>
/// <param name="Port">TCP port the daemon is listening on.</param>
/// <param name="ProcessId">OS process identifier when the daemon is running.</param>
/// <param name="PythonVersion">Detected Python interpreter version string.</param>
/// <param name="JobSpyVersion">Installed JobSpy library version, if available.</param>
public sealed record DaemonStatus(
    bool IsRunning,
    int Port,
    int? ProcessId,
    string? PythonVersion,
    string? JobSpyVersion);
