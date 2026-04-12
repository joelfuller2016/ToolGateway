using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.RxResume.Tests;

public sealed class StackRunningTest : IPluginTest<RxResumePlugin>
{
    private readonly RxResumeComposeDaemon _daemon;
    private readonly RxResumeConfig _config;

    public StackRunningTest(RxResumeComposeDaemon daemon, IOptions<RxResumeConfig> config)
    {
        _daemon = daemon;
        _config = config.Value;
    }

    public string TestName => "stack-running";
    public string Description => "Verifies the Docker Compose stack is running and /api/health responds";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "rxresume";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        if (!_daemon.IsRunning)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Stack not running. Containers: {_daemon.RunningContainers}. Error: {_daemon.LastError ?? "none"}", sw.Elapsed, _daemon.LastError);
        }

        try
        {
            using var http = new HttpClient
            {
                BaseAddress = new Uri($"http://localhost:{_config.HostPort}"),
                Timeout = TimeSpan.FromSeconds(10)
            };
            var response = await http.GetAsync("/api/health", ct);
            sw.Stop();

            return response.IsSuccessStatusCode
                ? new TestResult(true, TestName, PluginName, Category, $"Stack healthy on port {_config.HostPort} ({_daemon.RunningContainers} containers)", sw.Elapsed, null)
                : new TestResult(false, TestName, PluginName, Category, $"/api/health returned {response.StatusCode}", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category, $"Health check failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
