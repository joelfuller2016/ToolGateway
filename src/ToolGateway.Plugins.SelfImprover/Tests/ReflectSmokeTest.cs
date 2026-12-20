using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

public sealed class ReflectSmokeTest : IPluginTest<SelfImproverPlugin>
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly SelfImproverConfig _config;

    public ReflectSmokeTest(IHttpClientFactory httpClientFactory, IOptions<SelfImproverConfig> config)
    {
        _httpClientFactory = httpClientFactory;
        _config = config.Value;
    }

    public string TestName => "reflect-smoke";
    public string Description => "Submits an error for reflection and verifies reflectionId, reflection text, and root cause or suggested fix";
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
                taskType = "integration-test",
                error = "HTTP 404 when calling /api/users",
                context = "User API was recently migrated to v2"
            };
            var response = await client.PostAsJsonAsync("/api/self-improver/reflect", payload, ct);
            if (!response.IsSuccessStatusCode)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Expected 200, got {(int)response.StatusCode}", sw.Elapsed, null);
            }

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);

            var reflectionId = body.GetProperty("reflectionId").GetInt64();
            if (reflectionId <= 0)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"reflectionId invalid: {reflectionId}", sw.Elapsed, null);
            }

            var reflection = body.GetProperty("reflection").GetString();
            if (string.IsNullOrWhiteSpace(reflection))
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "Reflection text is empty", sw.Elapsed, null);
            }

            var hasRootCause = body.TryGetProperty("rootCause", out var rc) &&
                               !string.IsNullOrWhiteSpace(rc.GetString());
            var hasSuggestedFix = body.TryGetProperty("suggestedFix", out var sf) &&
                                  !string.IsNullOrWhiteSpace(sf.GetString());
            if (!hasRootCause && !hasSuggestedFix)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "Neither rootCause nor suggestedFix present", sw.Elapsed, null);
            }

            sw.Stop();
            return new TestResult(true, TestName, PluginName, Category,
                $"Reflect returned id={reflectionId}, rootCause={hasRootCause}, suggestedFix={hasSuggestedFix}",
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
