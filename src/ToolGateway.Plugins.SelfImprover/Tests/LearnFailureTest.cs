using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

public sealed class LearnFailureTest : IPluginTest<SelfImproverPlugin>
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly SelfImproverConfig _config;

    public LearnFailureTest(IHttpClientFactory httpClientFactory, IOptions<SelfImproverConfig> config)
    {
        _httpClientFactory = httpClientFactory;
        _config = config.Value;
    }

    public string TestName => "learn-failure";
    public string Description => "Reports a failed task outcome and verifies a reflection is created and stored";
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
                appName = "test-app",
                taskType = "scoring",
                input = "Score this resume",
                output = "Error: timeout after 30s",
                success = false
            };
            var response = await client.PostAsJsonAsync("/api/self-improver/learn", payload, ct);
            if (!response.IsSuccessStatusCode)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Expected 200, got {(int)response.StatusCode}", sw.Elapsed, null);
            }

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);

            var stored = body.GetProperty("stored").GetBoolean();
            if (!stored)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "stored is false", sw.Elapsed, null);
            }

            if (!body.TryGetProperty("reflectionId", out var reflectionIdProp) ||
                reflectionIdProp.ValueKind == JsonValueKind.Null)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "reflectionId is null or missing", sw.Elapsed, null);
            }

            var reflectionId = reflectionIdProp.GetInt64();
            if (reflectionId <= 0)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"reflectionId invalid: {reflectionId}", sw.Elapsed, null);
            }

            sw.Stop();
            return new TestResult(true, TestName, PluginName, Category,
                $"Learn failure: stored=true, reflectionId={reflectionId}", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
