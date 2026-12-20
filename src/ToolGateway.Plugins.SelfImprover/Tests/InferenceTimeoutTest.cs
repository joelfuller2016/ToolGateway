using System.Diagnostics;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.SelfImprover.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

/// <summary>
/// A completion that outlasts the per-call <c>TimeoutSeconds</c> is an upstream failure: it is logged, an optional step
/// continues past it, and the endpoint answers 503. Only the workflow deadline is reported as a 504, and caller
/// cancellation still propagates.
/// </summary>
public sealed class InferenceTimeoutTest : IPluginTest<SelfImproverPlugin>
{
    public string TestName => "inference-timeout";
    public string PluginName => "self-improver";
    public string Description => "A per-call inference timeout is an upstream failure (503, optional steps continue), not the workflow deadline (504)";
    public TestCategory Category => TestCategory.Unit;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        void Check(bool value, string error) { if (!value) errors.Add(error); }

        // Completions wait until their token fires: HttpClient's 1-second timeout, the deadline, or the caller.
        static async Task<string> Hang(CancellationToken token)
        {
            await Task.Delay(Timeout.Infinite, token);
            return "never";
        }

        SelfImproverService Create(SelfImproverConfig config, WorkflowInferenceFake inference, ISelfImproverDataService data) =>
            new(NullLogger<SelfImproverService>.Instance, Options.Create(config), data, null, inference);

        var perCallTimeout = new SelfImproverConfig { Enabled = true, TimeoutSeconds = 1, RequestTimeoutSeconds = 600 };

        // 1. A slow completion within the workflow deadline: an upstream failure, recorded in the process log.
        {
            var (data, state) = WorkflowDataFake.Create();
            using var inference = new WorkflowInferenceFake { Answer = (_, token) => Hang(token) };
            using var service = Create(perCallTimeout, inference, data);
            var timer = Stopwatch.StartNew();
            try
            {
                await service.ReflectAsync(new ReflectRequest("app", "task", "The import failed.", null), ct);
                errors.Add("Reflection succeeded although its completion timed out");
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                Check(ex is HttpRequestException, $"A per-call timeout surfaced as {ex.GetType().Name} ('{ex.Message}'), not as an upstream failure");
            }

            Check(timer.Elapsed < TimeSpan.FromSeconds(10), $"The per-call timeout took {timer.Elapsed.TotalSeconds:F1}s");
            Check(state.Logs.Any(l => (string?)l[0] == "reflect" && l[9] is false),
                "The timed-out reflection was not recorded as a failed reflect operation");
        }

        // 2. Auto-improve treats a timed-out reflection like any failed optional step: a warning, and the cycle goes on.
        {
            var (data, _) = WorkflowDataFake.Create();
            using var inference = new WorkflowInferenceFake
            {
                Answer = (system, token) =>
                    system.StartsWith("You are a systems analyst", StringComparison.Ordinal)
                        ? Task.FromResult("""{"issues":[{"pattern":"slow reflections","rootCause":"timeouts","action":"shorten prompts","priority":"high","category":"latency"}]}""")
                        : system.StartsWith("You are a reflective AI analyst", StringComparison.Ordinal)
                            ? Hang(token)
                            : Task.FromResult("""{"complete":true,"reason":"done"}""")
            };
            using var service = Create(perCallTimeout, inference, data);
            try
            {
                var result = await service.AutoImproveAsync(new AutoImproveRequest(1, null), ct);
                Check(result.CyclesRun == 1 && result.Cycles[0].Outcome.StartsWith("complete", StringComparison.Ordinal),
                    $"Auto-improve did not finish its cycle after a timed-out reflection: {result.Summary}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                errors.Add($"Auto-improve stopped at a timed-out optional reflection: {ex.GetType().Name} '{ex.Message}'");
            }
        }

        // 3. Over HTTP: the timed-out completion is a 503 like any upstream failure; only the workflow deadline is a 504.
        {
            var (data, _) = WorkflowDataFake.Create();
            using var inference = new WorkflowInferenceFake { Answer = (_, token) => Hang(token) };
            using var slowCall = Create(perCallTimeout, inference, data);
            var (status, body) = await PostReflectAsync(slowCall, perCallTimeout, ct);
            Check(status == 503, $"A per-call timeout returned {status} ({body}), expected the upstream-failure 503");

            var deadline = new SelfImproverConfig { Enabled = true, TimeoutSeconds = 30, RequestTimeoutSeconds = 1 };
            using var slowWorkflow = Create(deadline, inference, data);
            var (deadlineStatus, deadlineBody) = await PostReflectAsync(slowWorkflow, deadline, ct);
            Check(deadlineStatus == 504 && deadlineBody.Contains("deadline", StringComparison.Ordinal),
                $"The workflow deadline returned {deadlineStatus} ({deadlineBody}), expected 504");
        }

        // 4. Caller cancellation during a completion still propagates as cancellation.
        {
            var (data, _) = WorkflowDataFake.Create();
            using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
            using var inference = new WorkflowInferenceFake
            {
                Answer = (_, token) =>
                {
                    caller.Cancel();
                    return Hang(token);
                }
            };
            using var service = Create(new SelfImproverConfig { Enabled = true, TimeoutSeconds = 30 }, inference, data);
            try
            {
                await service.ReflectAsync(new ReflectRequest("app", "task", "The import failed.", null), caller.Token);
                errors.Add("Reflection succeeded although the caller cancelled");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // expected
            }
            catch (Exception ex)
            {
                errors.Add($"Caller cancellation surfaced as {ex.GetType().Name} ('{ex.Message}')");
            }
        }

        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Per-call inference timeouts are upstream failures; the workflow deadline and the caller still cancel" : string.Join("; ", errors),
            sw.Elapsed, null);
    }

    // Serves the plugin's routes from an isolated app on a loopback port and posts one reflection request.
    private static async Task<(int Status, string Body)> PostReflectAsync(SelfImproverService service, SelfImproverConfig config, CancellationToken ct)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "InferenceTimeoutTest" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton(service);
        builder.Services.AddSingleton(Options.Create(config));
        await using var app = builder.Build();
        new SelfImproverPlugin(NullLogger<SelfImproverPlugin>.Instance).RegisterRoutes(app);
        await app.StartAsync(ct);
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            using var client = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(30) };
            using var response = await client.PostAsJsonAsync("/api/self-improver/reflect", new { error = "The import failed." }, ct);
            return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
        }
        finally
        {
            await app.StopAsync(CancellationToken.None);
        }
    }
}
