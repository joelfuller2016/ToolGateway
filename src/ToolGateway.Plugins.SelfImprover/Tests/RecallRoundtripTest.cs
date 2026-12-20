using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

public sealed class RecallRoundtripTest : IPluginTest<SelfImproverPlugin>
{
    private readonly IHttpClientFactory _httpClientFactory;
    public RecallRoundtripTest(IHttpClientFactory httpClientFactory) => _httpClientFactory = httpClientFactory;

    public string TestName => "recall-roundtrip";
    public string Description => "Calls recall and verifies the response shape includes contextSummary, reflections, and skills";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "self-improver";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);

            var payload = new
            {
                appName = "test-app",
                taskType = "integration-test"
            };
            var response = await client.PostAsJsonAsync("/api/self-improver/recall", payload, ct);
            if (!response.IsSuccessStatusCode)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Expected 200, got {(int)response.StatusCode}", sw.Elapsed, null);
            }

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);

            var contextSummary = body.GetProperty("contextSummary").GetString();
            if (string.IsNullOrWhiteSpace(contextSummary))
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "contextSummary is empty", sw.Elapsed, null);
            }

            if (!body.TryGetProperty("reflections", out var reflections) ||
                reflections.ValueKind != JsonValueKind.Array)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "reflections is missing or not an array", sw.Elapsed, null);
            }

            if (!body.TryGetProperty("skills", out var skills) ||
                skills.ValueKind != JsonValueKind.Array)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "skills is missing or not an array", sw.Elapsed, null);
            }

            sw.Stop();
            return new TestResult(true, TestName, PluginName, Category,
                $"Recall shape valid: contextSummary length={contextSummary.Length}, " +
                $"reflections={reflections.GetArrayLength()}, skills={skills.GetArrayLength()}",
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
