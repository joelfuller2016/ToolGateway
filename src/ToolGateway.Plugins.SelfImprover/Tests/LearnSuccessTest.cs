using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

public sealed class LearnSuccessTest : IPluginTest<SelfImproverPlugin>
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly SelfImproverConfig _config;

    public LearnSuccessTest(IHttpClientFactory httpClientFactory, IOptions<SelfImproverConfig> config)
    {
        _httpClientFactory = httpClientFactory;
        _config = config.Value;
    }

    public string TestName => "learn-success";
    public string Description => "Reports a successful task outcome and verifies a skill is extracted and stored";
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
                input = "Score this resume against a job",
                output = "Score: 85/100 based on matching keywords",
                success = true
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

            if (!body.TryGetProperty("skillId", out var skillIdProp) ||
                skillIdProp.ValueKind == JsonValueKind.Null)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "skillId is null or missing", sw.Elapsed, null);
            }

            var skillId = skillIdProp.GetInt64();
            if (skillId <= 0)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"skillId invalid: {skillId}", sw.Elapsed, null);
            }

            sw.Stop();
            return new TestResult(true, TestName, PluginName, Category,
                $"Learn success: stored=true, skillId={skillId}", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
