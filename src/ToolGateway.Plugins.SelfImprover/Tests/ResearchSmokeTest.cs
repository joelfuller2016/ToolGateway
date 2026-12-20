using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

public sealed class ResearchSmokeTest : IPluginTest<SelfImproverPlugin>
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly SelfImproverConfig _config;

    public ResearchSmokeTest(IHttpClientFactory httpClientFactory, IOptions<SelfImproverConfig> config)
    {
        _httpClientFactory = httpClientFactory;
        _config = config.Value;
    }

    public string TestName => "research-smoke";
    public string Description => "Submits a research query and verifies a non-empty summary is returned with the matching query";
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
                query = "What are the benefits of test-driven development?"
            };
            var response = await client.PostAsJsonAsync("/api/self-improver/research", payload, ct);
            if (!response.IsSuccessStatusCode)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Expected 200, got {(int)response.StatusCode}", sw.Elapsed, null);
            }

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);

            var summary = body.GetProperty("summary").GetString();
            if (string.IsNullOrWhiteSpace(summary))
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "Summary is empty", sw.Elapsed, null);
            }

            var query = body.GetProperty("query").GetString();
            if (query != payload.query)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Query mismatch: expected '{payload.query}', got '{query}'", sw.Elapsed, null);
            }

            sw.Stop();
            return new TestResult(true, TestName, PluginName, Category,
                $"Research returned summary length={summary.Length}", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
