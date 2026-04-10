using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Tests AppProcessManager launch, status check, output capture, and stop operations.
/// Launches a real process (cmd /c echo), verifies it tracked correctly, then stops it.
/// </summary>
public sealed class AppProcessManagerTest : IPluginTest<ProxyGatewayMarker>
{
    public string TestName => "app-process-manager";
    public string Description => "Tests process launch, IsRunning, GetPid, GetOutput, Stop";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "local-apps";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var logger = LoggerFactory.Create(_ => { }).CreateLogger<AppProcessManager>();
        using var pm = new AppProcessManager(logger);

        const int testAppId = -999; // Negative ID to avoid collision with real apps

        try
        {
            // Test 1: IsRunning for non-existent app returns false
            if (pm.IsRunning(testAppId))
                errors.Add("IsRunning returned true for non-existent app");

            // Test 2: GetPid for non-existent app returns null
            if (pm.GetPid(testAppId) is not null)
                errors.Add("GetPid returned non-null for non-existent app");

            // Test 3: GetOutput for non-existent app returns empty
            if (pm.GetOutput(testAppId) != string.Empty)
                errors.Add("GetOutput returned non-empty for non-existent app");

            // Test 4: Launch a short-lived process that produces output
            var launched = pm.Launch(testAppId, "test-process",
                "ping -n 3 127.0.0.1", Path.GetTempPath());

            if (!launched)
            {
                errors.Add("Launch returned false");
            }
            else
            {
                // Give it a moment to start
                await Task.Delay(500, ct);

                // Test 5: IsRunning should be true (ping takes ~2 seconds)
                if (!pm.IsRunning(testAppId))
                    errors.Add("IsRunning returned false for running process");

                // Test 6: GetPid should return a valid PID
                var pid = pm.GetPid(testAppId);
                if (pid is null || pid <= 0)
                    errors.Add($"GetPid returned invalid value: {pid}");

                // Test 7: Launch same ID while running should return true (already running)
                var relaunch = pm.Launch(testAppId, "test-process",
                    "echo duplicate", Path.GetTempPath());
                if (!relaunch)
                    errors.Add("Re-launch of running process returned false");

                // Test 8: Stop the process
                pm.Stop(testAppId);
                await Task.Delay(200, ct);

                if (pm.IsRunning(testAppId))
                    errors.Add("IsRunning returned true after Stop");

                if (pm.GetPid(testAppId) is not null)
                    errors.Add("GetPid returned non-null after Stop");
            }

            // Test 9: Stop non-existent is safe (no-op)
            pm.Stop(-998);

            // Test 10: Launch and verify output capture
            const int testAppId2 = -998;
            var launched2 = pm.Launch(testAppId2, "echo-test",
                "echo hello-from-test", Path.GetTempPath());

            if (launched2)
            {
                // Wait for the short process to complete and output to be captured
                await Task.Delay(1500, ct);

                var output = pm.GetOutput(testAppId2);
                if (!output.Contains("hello-from-test"))
                    errors.Add($"Output capture failed. Got: '{output.Trim()}'");

                pm.Stop(testAppId2);
            }
            else
            {
                errors.Add("Launch of echo-test failed");
            }
        }
        catch (Exception ex)
        {
            errors.Add($"Exception: {ex.Message}");
        }
        finally
        {
            // Cleanup
            pm.Stop(testAppId);
        }

        sw.Stop();

        if (errors.Count > 0)
        {
            return new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} process manager error(s)", sw.Elapsed,
                string.Join("\n", errors));
        }

        return new TestResult(true, TestName, PluginName, Category,
            "Process launch, status, output capture, and stop all working",
            sw.Elapsed, null);
    }
}
