using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

public sealed class EvaluateSmokeTest : IPluginTest<SelfImproverPlugin>
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly SelfImproverConfig _config;

    public EvaluateSmokeTest(IHttpClientFactory httpClientFactory, IOptions<SelfImproverConfig> config)
    {
        _httpClientFactory = httpClientFactory;
        _config = config.Value;
    }

    public string TestName => "evaluate-smoke";
    public string Description => "Sends an output for evaluation and verifies score and explanation are returned";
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
                output = "The sky is blue because of Rayleigh scattering of sunlight.",
                criteria = "scientific accuracy, clarity, completeness"
            };
            var response = await client.PostAsJsonAsync("/api/self-improver/evaluate", payload, ct);
            if (!response.IsSuccessStatusCode)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Expected 200, got {(int)response.StatusCode}", sw.Elapsed, null);
            }

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);

            var score = body.GetProperty("score").GetDouble();
            if (score <= 0 || score > 100)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Score out of range: {score}", sw.Elapsed, null);
            }

            var explanation = body.GetProperty("explanation").GetString();
            if (string.IsNullOrWhiteSpace(explanation))
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "Explanation is empty", sw.Elapsed, null);
            }

            sw.Stop();
            return new TestResult(true, TestName, PluginName, Category,
                $"Evaluate returned score={score}, explanation length={explanation.Length}", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
