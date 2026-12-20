using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.AiCounsel.Tests;

/// <summary>
/// Unit test that verifies ai-counsel Python server is installed correctly.
/// </summary>
public sealed class InstallationTest : IPluginTest<AiCounselPlugin>
{
    private readonly AiCounselService _service;

    public InstallationTest(AiCounselService service) => _service = service;

    public string TestName => "installation-check";
    public string Description => "Verifies ai-counsel Python server files exist";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "ai-counsel";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var installed = _service.IsInstalled();
        sw.Stop();

        return Task.FromResult(new TestResult(
            installed, TestName, PluginName, Category,
            installed ? "ai-counsel server.py and Python venv found" : "ai-counsel not installed — check LocalPath and PythonPath",
            sw.Elapsed, null));
    }
}
