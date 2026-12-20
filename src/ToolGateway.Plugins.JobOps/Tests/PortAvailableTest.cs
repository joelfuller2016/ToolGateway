using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobOps.Tests;

/// <summary>
/// Verifies the configured host port is either in use by job-ops or available for binding.
/// </summary>
public sealed class PortAvailableTest : IPluginTest<JobOpsPlugin>
{
    private readonly JobOpsConfig _config;
    private readonly JobOpsDockerDaemon _daemon;

    public PortAvailableTest(IOptions<JobOpsConfig> config, JobOpsDockerDaemon daemon)
    {
        _config = config.Value;
        _daemon = daemon;
    }

    public string TestName => "port-available";
    public string Description => "Checks the configured host port is available or already owned by job-ops";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "jobops";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        // If daemon reports running, port is in use by us — that's fine
        if (_daemon.IsRunning)
        {
            sw.Stop();
            return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
                $"Port {_config.HostPort} in use by job-ops container", sw.Elapsed, null));
        }

        // Check if something else is using the port
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, _config.HostPort);
            listener.Start();
            listener.Stop();

            sw.Stop();
            return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
                $"Port {_config.HostPort} is available for binding", sw.Elapsed, null));
        }
        catch (SocketException)
        {
            sw.Stop();
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                $"Port {_config.HostPort} is already in use by another process (not job-ops)", sw.Elapsed, null));
        }
    }
}
