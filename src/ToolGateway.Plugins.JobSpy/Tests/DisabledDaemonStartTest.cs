using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobSpy.Tests;

/// <summary>
/// Starts the real JobSpy daemon service for a disabled plugin whose DaemonAutoStart is on and verifies it does
/// nothing: no Python detection, clone, pip install or process. Python and the checkout point at a missing folder,
/// so a service that ignored the disabled plugin would stop at Python detection and record an install error.
/// </summary>
public sealed class DisabledDaemonStartTest : IPluginTest<JobSpyPlugin>
{
    public string TestName => "disabled-daemon-no-start";
    public string Description => "Starts the daemon service of a disabled plugin with DaemonAutoStart on and verifies it does nothing";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "jobspy";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var missing = Path.Combine(Path.GetTempPath(), $"tg-jobspy-daemon-{Guid.NewGuid():N}");
        var config = new JobSpyConfig
        {
            Enabled = false,
            DaemonAutoStart = true,
            LocalPath = Path.Combine(missing, "repo"),
            PythonPath = Path.Combine(missing, "python.exe")
        };

        using var daemon = new JobSpyDaemon(NullLogger<JobSpyDaemon>.Instance, Options.Create(config));
        await daemon.StartAsync(ct);
        if (daemon.ExecuteTask is { } execute)
            await execute.WaitAsync(TimeSpan.FromSeconds(20), ct);
        await daemon.StopAsync(ct);
        sw.Stop();

        var errors = new List<string>();
        if (daemon.InstallError is not null || daemon.PythonVersion is not null || daemon.IsInstalled)
            errors.Add($"the service set up Python for a disabled plugin (install error: {daemon.InstallError ?? "none"})");
        if (daemon.IsRunning)
            errors.Add("a daemon process is running");
        if (Directory.Exists(missing))
            errors.Add($"the service created {missing}");

        return errors.Count == 0
            ? new TestResult(true, TestName, PluginName, Category,
                "The daemon service of a disabled plugin did nothing although DaemonAutoStart is on", sw.Elapsed, null)
            : new TestResult(false, TestName, PluginName, Category,
                $"Disabled plugin's daemon service acted: {string.Join("; ", errors)}", sw.Elapsed, string.Join("; ", errors));
    }
}
