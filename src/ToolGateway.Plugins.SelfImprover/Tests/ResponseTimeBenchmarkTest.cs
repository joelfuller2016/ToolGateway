using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

public sealed class ResponseTimeBenchmarkTest : IPluginTest<SelfImproverPlugin>
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly SelfImproverConfig _config;

    public ResponseTimeBenchmarkTest(IHttpClientFactory httpClientFactory, IOptions<SelfImproverConfig> config)
    {
        _httpClientFactory = httpClientFactory;
        _config = config.Value;
    }

    public string TestName => "response-time-benchmark";
    public string Description => "Runs 3 operations sequentially (status, evaluate, chat) and verifies total time is under 60 seconds";
    public TestCategory Category => TestCategory.EndToEnd;
    public string PluginName => "self-improver";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        if (LiveTestGate.SkipWhenDisabled(_config, this) is { } skipped)
            return skipped;

        var sw = Stopwatch.StartNew();
        try
        {
            using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);

            // 1. GET /status
            var statusSw = Stopwatch.StartNew();
            var statusResponse = await client.GetAsync("/api/self-improver/status", ct);
            statusSw.Stop();
            if (!statusResponse.IsSuccessStatusCode)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Status check failed: {(int)statusResponse.StatusCode}", sw.Elapsed, null);
            }

            // 2. POST /evaluate (simple)
            var evalSw = Stopwatch.StartNew();
            var evalPayload = new
            {
                output = "Test output",
                criteria = "clarity"
            };
            var evalResponse = await client.PostAsJsonAsync("/api/self-improver/evaluate", evalPayload, ct);
            evalSw.Stop();
            if (!evalResponse.IsSuccessStatusCode)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Evaluate failed: {(int)evalResponse.StatusCode}", sw.Elapsed, null);
            }

            // 3. POST /chat (simple)
            var chatSw = Stopwatch.StartNew();
            var chatPayload = new
            {
                messages = new[]
                {
                    new { role = "user", content = "Say OK" }
                },
                stream = false
            };
            var chatResponse = await client.PostAsJsonAsync("/api/self-improver/chat", chatPayload, ct);
            chatSw.Stop();
            if (!chatResponse.IsSuccessStatusCode)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Chat failed: {(int)chatResponse.StatusCode}", sw.Elapsed, null);
            }

            sw.Stop();

            var totalMs = sw.ElapsedMilliseconds;
            var breakdown = $"status={statusSw.ElapsedMilliseconds}ms, " +
                            $"evaluate={evalSw.ElapsedMilliseconds}ms, " +
                            $"chat={chatSw.ElapsedMilliseconds}ms, " +
                            $"total={totalMs}ms";

            if (totalMs > 60_000)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    $"Total time {totalMs}ms exceeds 60s threshold. {breakdown}",
                    sw.Elapsed, null);
            }

            return new TestResult(true, TestName, PluginName, Category,
                $"All operations completed within budget. {breakdown}",
                sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
