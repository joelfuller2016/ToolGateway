using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

public sealed class RefineSmokeTest : IPluginTest<SelfImproverPlugin>
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly SelfImproverConfig _config;

    public RefineSmokeTest(IHttpClientFactory httpClientFactory, IOptions<SelfImproverConfig> config)
    {
        _httpClientFactory = httpClientFactory;
        _config = config.Value;
    }

    public string TestName => "refine-smoke";
    public string Description => "Submits a refinement request and verifies output, score, iterations, and history";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "self-improver";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        if (LiveTestGate.SkipWhenDisabled(_config, this) is { } skipped)
            return skipped;

        var sw = Stopwatch.StartNew();
        try
        {
            using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);

            var payload = new
            {
                input = "Write a one-sentence definition of recursion",
                criteria = "accuracy, brevity",
                maxIterations = 2
            };
            var response = await client.PostAsJsonAsync("/api/self-improver/refine", payload, ct);
            if (!response.IsSuccessStatusCode)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Expected 200, got {(int)response.StatusCode}", sw.Elapsed, null);
            }

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);

            var output = body.GetProperty("output").GetString();
            if (string.IsNullOrWhiteSpace(output))
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "Output is empty", sw.Elapsed, null);
            }

            var score = body.GetProperty("score").GetDouble();
            if (score < 0 || score > 100)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Score out of range: {score}", sw.Elapsed, null);
            }

            var iterations = body.GetProperty("iterations").GetInt32();
            if (iterations < 1 || iterations > 2)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Iterations out of range: {iterations}", sw.Elapsed, null);
            }

            var history = body.GetProperty("history");
            if (history.GetArrayLength() < 1)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "History array is empty", sw.Elapsed, null);
            }

            sw.Stop();
            return new TestResult(true, TestName, PluginName, Category,
                $"Refine completed: score={score}, iterations={iterations}, history={history.GetArrayLength()}",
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
