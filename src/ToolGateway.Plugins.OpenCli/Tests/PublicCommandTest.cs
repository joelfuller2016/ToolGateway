using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.OpenCli.Models;

namespace ToolGateway.Plugins.OpenCli.Tests;

/// <summary>
/// Runs a public (no-browser-required) command like hackernews top to verify end-to-end execution.
/// </summary>
public sealed class PublicCommandTest : IPluginTest<OpenCliPlugin>
{
    private readonly OpenCliService _service;

    public PublicCommandTest(OpenCliService service)
    {
        _service = service;
    }

    public string TestName => "public-command";
    public string Description => "Runs a public command (hackernews top) to verify end-to-end execution";
    public TestCategory Category => TestCategory.EndToEnd;
    public string PluginName => "opencli";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var request = new RunCommandRequest(
                Site: "hackernews",
                Command: "top",
                Args: ["--limit", "3"],
                Format: "json");

            var result = await _service.RunCommandAsync(request, ct);
            sw.Stop();

            if (result.ExitCode == 0 && !string.IsNullOrWhiteSpace(result.Output))
            {
                return new TestResult(true, TestName, PluginName, Category,
                    "Public command hackernews top executed successfully", sw.Elapsed, null);
            }

            return new TestResult(false, TestName, PluginName, Category,
                $"Command returned exit code {result.ExitCode}: {result.Output[..Math.Min(200, result.Output.Length)]}",
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Public command test failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
