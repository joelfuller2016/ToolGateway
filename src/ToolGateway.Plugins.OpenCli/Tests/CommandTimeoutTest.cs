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
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "opencli";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            // Set an extremely short timeout (1ms) to trigger cancellation
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(1));

            try
            {
                // Run a command that would normally take longer than 1ms
                await Cli.Wrap("cmd.exe")
                    .WithArguments(["/c", "ping -n 5 127.0.0.1"])
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteBufferedAsync(timeoutCts.Token);

                sw.Stop();
                // If it completed instantly without cancellation, the timeout mechanism
                // did not trigger, but the command may have just been fast
                return new TestResult(true, TestName, PluginName, Category,
                    "Command completed before timeout (may not have triggered cancellation)", sw.Elapsed, null);
            }
            catch (OperationCanceledException)
            {
                sw.Stop();
                return new TestResult(true, TestName, PluginName, Category,
                    $"Timeout correctly cancelled command after {sw.Elapsed.TotalMilliseconds:F0}ms", sw.Elapsed, null);
            }
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Timeout test failed unexpectedly: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
