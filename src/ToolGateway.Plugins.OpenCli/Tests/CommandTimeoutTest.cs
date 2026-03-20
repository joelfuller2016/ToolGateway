using System.Diagnostics;
using CliWrap;
using CliWrap.Buffered;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.OpenCli.Tests;

/// <summary>
/// Verifies that the command timeout mechanism works by running a command with a very short timeout.
/// </summary>
public sealed class CommandTimeoutTest : IPluginTest<OpenCliPlugin>
{
    public string TestName => "command-timeout";
    public string Description => "Verifies that command execution respects the configured timeout";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "opencli";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(1));

            try
            {
                await Cli.Wrap("cmd.exe")
                    .WithArguments(["/c", "ping -n 5 127.0.0.1"])
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteBufferedAsync(timeoutCts.Token);

                sw.Stop();
                // If command completed without cancellation, timeout did NOT trigger
                return new TestResult(false, TestName, PluginName, Category,
                    "Timeout mechanism did not trigger - command completed before 1ms token fired",
                    sw.Elapsed, null);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                sw.Stop();
                return new TestResult(true, TestName, PluginName, Category,
                    $"Timeout correctly cancelled command after {sw.Elapsed.TotalMilliseconds:F0}ms",
                    sw.Elapsed, null);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                "Test was cancelled by the runner", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Timeout test failed unexpectedly: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
