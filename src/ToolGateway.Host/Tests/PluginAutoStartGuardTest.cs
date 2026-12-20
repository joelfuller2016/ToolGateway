using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;
using ToolGateway.Plugins.FlareSolverr;
using ToolGateway.Plugins.JobOps;
using ToolGateway.Plugins.JobSpy;
using ToolGateway.Plugins.OpenCli;
using ToolGateway.Plugins.RxResume;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Verifies the start guard every plugin daemon asks first: with each daemon's real configuration type, a daemon
/// starts only when the plugin is enabled and its own auto-start flag is set.
/// </summary>
public sealed class PluginAutoStartGuardTest : IPluginTest<ProxyGatewayMarker>
{
    public string TestName => "plugin-autostart-guard";
    public string Description => "Verifies a disabled plugin's daemon never starts, whatever its auto-start flag says";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "gateway";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        // Each entry applies (enabled, autoStart) to the real config type and asks the guard with that daemon's flag.
        var daemons = new (string Daemon, Func<bool, bool, bool> Starts)[]
        {
            ("OpenCli DaemonManager", (enabled, autoStart) =>
            {
                var c = new OpenCliConfig { Enabled = enabled, DaemonAutoStart = autoStart };
                return PluginAutoStart.ShouldStart(c.Enabled, c.DaemonAutoStart);
            }),
            ("FlareSolverrDaemon", (enabled, autoStart) =>
            {
                var c = new FlareSolverrConfig { Enabled = enabled, AutoStart = autoStart };
                return PluginAutoStart.ShouldStart(c.Enabled, c.AutoStart);
            }),
            ("JobSpyDaemon", (enabled, autoStart) =>
            {
                var c = new JobSpyConfig { Enabled = enabled, DaemonAutoStart = autoStart };
                return PluginAutoStart.ShouldStart(c.Enabled, c.DaemonAutoStart);
            }),
            ("JobOpsDockerDaemon", (enabled, autoStart) =>
            {
                var c = new JobOpsConfig { Enabled = enabled, ContainerAutoStart = autoStart };
                return PluginAutoStart.ShouldStart(c.Enabled, c.ContainerAutoStart);
            }),
            ("RxResumeComposeDaemon", (enabled, autoStart) =>
            {
                var c = new RxResumeConfig { Enabled = enabled, ContainerAutoStart = autoStart };
                return PluginAutoStart.ShouldStart(c.Enabled, c.ContainerAutoStart);
            })
        };

        foreach (var (daemon, starts) in daemons)
        {
            if (starts(false, true))
                errors.Add($"{daemon} starts for a disabled plugin whose auto-start flag is on");
            if (starts(true, false))
                errors.Add($"{daemon} starts with its auto-start flag off");
            if (starts(false, false))
                errors.Add($"{daemon} starts for a disabled plugin with auto-start off");
            if (!starts(true, true))
                errors.Add($"{daemon} does not start for an enabled plugin with auto-start on");
        }
        sw.Stop();

        return Task.FromResult(errors.Count == 0
            ? new TestResult(true, TestName, PluginName, Category,
                $"All {daemons.Length} daemons start only when enabled with auto-start on", sw.Elapsed, null)
            : new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} guard problem(s): {string.Join("; ", errors)}", sw.Elapsed, string.Join("; ", errors)));
    }
}
