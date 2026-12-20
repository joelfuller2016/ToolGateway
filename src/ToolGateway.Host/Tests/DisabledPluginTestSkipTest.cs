using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;
using ToolGateway.Plugins.JobSpy;
using ToolGateway.Plugins.JobSpy.Tests;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Verifies the test runner reports a disabled plugin's live tests as skipped without running them, still runs that
/// plugin's unit tests, and runs every test of an enabled plugin or of a group that is not a plugin. It uses the real
/// runner, plugin manager and JobSpy tests; their daemon and service point at a missing folder and a closed loopback
/// port, so a test that runs by mistake cannot start or reach anything.
/// </summary>
public sealed class DisabledPluginTestSkipTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IServiceProvider _services;

    public DisabledPluginTestSkipTest(IServiceProvider services) => _services = services;

    public string TestName => "disabled-plugin-test-skip";
    public string Description => "Verifies a disabled plugin's live tests are skipped while its unit tests still run";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var missing = Path.Combine(Path.GetTempPath(), $"tg-skip-test-{Guid.NewGuid():N}");
        var port = ClosedLoopbackPort();
        var disabled = new JobSpyConfig { Enabled = false, LocalPath = missing, DaemonPort = port, TimeoutSeconds = 10 };
        var enabled = new JobSpyConfig { Enabled = true, LocalPath = missing, DaemonPort = port, TimeoutSeconds = 10 };

        using var daemon = new JobSpyDaemon(NullLogger<JobSpyDaemon>.Instance, Options.Create(disabled));
        using var disabledService = new JobSpyService(NullLogger<JobSpyService>.Instance, Options.Create(disabled));
        using var enabledService = new JobSpyService(NullLogger<JobSpyService>.Instance, Options.Create(enabled));
        var whileDisabled = await RunnerAsync(disabled);
        var whileEnabled = await RunnerAsync(enabled);

        // A disabled plugin's live tests do not run: daemon-startup would restart the daemon.
        IPluginTestBase[] liveTests = [new DaemonStartupTest(daemon, Options.Create(disabled)), new ScrapeSmokeTest(disabledService)];
        foreach (var live in liveTests)
        {
            var result = await whileDisabled.ExecuteTestSafe("jobspy", live, ct);
            if (!result.Passed || !IsSkip(result))
                errors.Add($"{live.TestName} ran for the disabled plugin: {result.Message}");
        }

        // Its unit tests still run.
        var unit = await whileDisabled.ExecuteTestSafe("jobspy", new JobDeduplicationTest(), ct);
        if (!unit.Passed || IsSkip(unit))
            errors.Add($"job-deduplication did not run for the disabled plugin: {unit.Message}");

        // An enabled plugin's live tests run: nothing listens on the port, so scrape-smoke fails.
        var whenEnabled = await whileEnabled.ExecuteTestSafe("jobspy", new ScrapeSmokeTest(enabledService), ct);
        if (whenEnabled.Passed || IsSkip(whenEnabled))
            errors.Add($"scrape-smoke did not run for the enabled plugin: {whenEnabled.Message}");

        // A group that is not a registered plugin is never skipped.
        var outside = await whileDisabled.ExecuteTestSafe("gateway", new ScrapeSmokeTest(disabledService), ct);
        if (IsSkip(outside))
            errors.Add($"A test outside any plugin was skipped: {outside.Message}");

        if (Directory.Exists(missing))
            errors.Add($"A test created {missing}");
        sw.Stop();

        return errors.Count == 0
            ? new TestResult(true, TestName, PluginName, Category,
                "A disabled plugin's live tests were skipped and its unit test ran; an enabled plugin's live test ran", sw.Elapsed, null)
            : new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} problem(s): {string.Join("; ", errors)}", sw.Elapsed, string.Join("; ", errors));
    }

    private async Task<TestRunnerService> RunnerAsync(JobSpyConfig config)
    {
        var plugins = new PluginManager(_services, NullLogger<PluginManager>.Instance);
        await plugins.RegisterPlugin(new JobSpyPlugin(NullLogger<JobSpyPlugin>.Instance), config);
        return new TestRunnerService(new TestDiscoveryService(_services), plugins, NullLogger<TestRunnerService>.Instance);
    }

    private static bool IsSkip(TestResult result) =>
        result.Message?.StartsWith("Skipped:", StringComparison.Ordinal) == true;

    private static int ClosedLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
