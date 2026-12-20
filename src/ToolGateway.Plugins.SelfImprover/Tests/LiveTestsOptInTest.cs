using System.Diagnostics;
using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

/// <summary>
/// The live tests of the workflow endpoints call ZeroRouter through the gateway, and those endpoints refuse work while
/// SelfImprover is disabled, its default. With the plugin disabled each live test must skip without sending a request,
/// so a default test run does not report the intentional disablement as failed workflows; enabled, each one runs.
/// </summary>
public sealed class LiveTestsOptInTest : IPluginTest<SelfImproverPlugin>
{
    public string TestName => "live-tests-opt-in";
    public string PluginName => "self-improver";
    public string Description => "The live workflow tests skip without a request while SelfImprover is disabled, and run once it is enabled";
    public TestCategory Category => TestCategory.Unit;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        foreach (var enabled in new[] { false, true })
        {
            var gateway = new RecordingHttpClientFactory();
            var options = Options.Create(new SelfImproverConfig { Enabled = enabled });
            IPluginTestBase[] live =
            [
                new RefineSmokeTest(gateway, options), new ReflectSmokeTest(gateway, options), new EvaluateSmokeTest(gateway, options),
                new ChatSmokeTest(gateway, options), new LearnSuccessTest(gateway, options), new LearnFailureTest(gateway, options),
                new ResearchSmokeTest(gateway, options), new ResponseTimeBenchmarkTest(gateway, options)
            ];

            foreach (var test in live)
            {
                var before = gateway.Requests;
                var result = await test.RunAsync(ct);
                var sent = gateway.Requests - before;
                var skipped = result.Message?.StartsWith("Skipped: ", StringComparison.Ordinal) == true;
                if (!enabled && (!result.Passed || !skipped || sent != 0))
                    errors.Add($"{test.TestName}, disabled: expected a skip with no request, got passed={result.Passed} '{result.Message}' after {sent} request(s)");
                if (enabled && (skipped || sent == 0))
                    errors.Add($"{test.TestName}, enabled: expected the live test to call the gateway, got '{result.Message}' after {sent} request(s)");
            }
        }

        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "The live workflow tests skip while SelfImprover is disabled and run once it is enabled" : string.Join("; ", errors),
            sw.Elapsed, null);
    }

    /// <summary>The gateway's own HTTP surface as the live tests reach it, answering as a disabled workflow endpoint does.</summary>
    private sealed class RecordingHttpClientFactory : IHttpClientFactory
    {
        private int _requests;

        public int Requests => Volatile.Read(ref _requests);

        public HttpClient CreateClient(string name) => new(new Handler(this)) { BaseAddress = new Uri("http://127.0.0.1/") };

        private sealed class Handler(RecordingHttpClientFactory owner) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                Interlocked.Increment(ref owner._requests);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.UnprocessableEntity)
                {
                    Content = new StringContent("""{"error":"SelfImprover is disabled; enable it explicitly after evaluation."}""", Encoding.UTF8, "application/json")
                });
            }
        }
    }
}
