using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

public sealed class ChatSmokeTest : IPluginTest<SelfImproverPlugin>
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly SelfImproverConfig _config;

    public ChatSmokeTest(IHttpClientFactory httpClientFactory, IOptions<SelfImproverConfig> config)
    {
        _httpClientFactory = httpClientFactory;
        _config = config.Value;
    }

    public string TestName => "chat-smoke";
    public string Description => "Sends a simple chat message and verifies content, model, and token usage are returned";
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
                messages = new[]
                {
                    new { role = "user", content = "Say hello in exactly 3 words" }
                },
                stream = false
            };
            var response = await client.PostAsJsonAsync("/api/self-improver/chat", payload, ct);
            if (!response.IsSuccessStatusCode)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Expected 200, got {(int)response.StatusCode}", sw.Elapsed, null);
            }

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);

            var content = body.GetProperty("content").GetString();
            if (string.IsNullOrWhiteSpace(content))
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "Content is empty", sw.Elapsed, null);
            }

            var model = body.GetProperty("model").GetString();
            if (string.IsNullOrWhiteSpace(model))
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "Model is empty", sw.Elapsed, null);
            }

            var tokensUsed = body.GetProperty("tokensUsed").GetInt32();
            if (tokensUsed < 0)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"tokensUsed is negative: {tokensUsed}", sw.Elapsed, null);
            }

            sw.Stop();
            return new TestResult(true, TestName, PluginName, Category,
                $"Chat returned content length={content.Length}, model={model}, tokens={tokensUsed}",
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
