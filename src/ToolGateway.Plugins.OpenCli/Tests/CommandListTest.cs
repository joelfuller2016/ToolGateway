using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.OpenCli.Tests;

/// <summary>
/// Verifies that opencli list returns available commands.
/// </summary>
public sealed class CommandListTest : IPluginTest<OpenCliPlugin>
{
    private readonly OpenCliService _service;

    public CommandListTest(OpenCliService service)
    {
        _service = service;
    }

    public string TestName => "command-list";
    public string Description => "Runs opencli list and verifies commands are returned";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "opencli";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var commands = await _service.ListCommandsAsync(ct);
            sw.Stop();

            if (commands.Count > 0)
            {
                return new TestResult(true, TestName, PluginName, Category,
                    $"Listed {commands.Count} available commands", sw.Elapsed, null);
            }

            return new TestResult(false, TestName, PluginName, Category,
                "No commands returned from opencli list", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Command list failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
