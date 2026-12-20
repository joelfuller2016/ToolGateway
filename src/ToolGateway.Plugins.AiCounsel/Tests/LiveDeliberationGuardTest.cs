using System.ComponentModel;
using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.AiCounsel.Tests;

/// <summary>
/// Runs the live deliberation tests (<see cref="DeliberateSmokeTest"/>, <see cref="ResponseTimeBenchmarkTest"/>) against
/// a stand-in installation: an empty <c>server.py</c>, a <c>python.exe</c> that cannot start, and a loopback health
/// endpoint in place of ZeroRouter. Enabled, their requests pass every deliberation guard and reach the process launch,
/// so they name explicit participants within the budget; disabled (the default), they skip without contacting anything.
/// </summary>
public sealed class LiveDeliberationGuardTest : IPluginTest<AiCounselPlugin>
{
    public string TestName => "live-deliberation-guards";
    public string PluginName => "ai-counsel";
    public string Description => "The live deliberation tests send explicit participants within the budget, and skip while AI Counsel is disabled";
    public TestCategory Category => TestCategory.Unit;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var install = Directory.CreateTempSubdirectory("tg-ai-counsel-guard-");
        var healthChecks = 0;

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "LiveDeliberationGuardTest" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var zeroRouter = builder.Build();
        zeroRouter.MapGet("/health", () =>
        {
            Interlocked.Increment(ref healthChecks);
            return Results.Ok();
        });
        await zeroRouter.StartAsync(ct);
        try
        {
            // An installation as IsInstalled sees it; the empty python.exe is not a program, so no process ever runs.
            File.WriteAllBytes(Path.Combine(install.FullName, "server.py"), []);
            var python = Path.Combine(install.FullName, "python.exe");
            File.WriteAllBytes(python, []);
            var address = zeroRouter.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();

            foreach (var enabled in new[] { true, false })
            {
                var config = new AiCounselConfig { Enabled = enabled, LocalPath = install.FullName, PythonPath = python, ZeroRouterUrl = address };
                using var service = new AiCounselService(NullLogger<AiCounselService>.Instance, Options.Create(config));
                var options = Options.Create(config);
                foreach (var test in new IPluginTestBase[] { new DeliberateSmokeTest(service, options), new ResponseTimeBenchmarkTest(service, options) })
                {
                    var checksBefore = Volatile.Read(ref healthChecks);
                    var result = await test.RunAsync(ct);
                    if (enabled)
                    {
                        // Reaching Process.Start means the rounds and participants passed the service's budget checks.
                        if (result.Exception is not Win32Exception)
                        {
                            errors.Add($"{test.TestName}, enabled: expected the deliberation to reach the process launch, got " +
                                       $"passed={result.Passed} '{result.Message}' ({result.Exception?.GetType().Name ?? "no exception"})");
                        }
                    }
                    else if (!result.Passed || result.Message?.StartsWith("Skipped: ", StringComparison.Ordinal) != true ||
                             Volatile.Read(ref healthChecks) != checksBefore)
                    {
                        errors.Add($"{test.TestName}, disabled: expected a skip that contacts nothing, got passed={result.Passed} " +
                                   $"'{result.Message}' after {Volatile.Read(ref healthChecks) - checksBefore} health check(s)");
                    }
                }
            }
        }
        finally
        {
            await zeroRouter.StopAsync(CancellationToken.None);
            install.Delete(recursive: true);
        }

        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "The live deliberation tests send explicit participants and skip while AI Counsel is disabled" : string.Join("; ", errors),
            sw.Elapsed, null);
    }
}
