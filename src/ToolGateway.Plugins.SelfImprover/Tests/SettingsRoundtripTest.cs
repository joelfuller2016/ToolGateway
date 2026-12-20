using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

/// <summary>
/// Unit test that verifies settings can be written and read back via the settings endpoint.
/// </summary>
public sealed class SettingsRoundtripTest : IPluginTest<SelfImproverPlugin>
{
    private readonly IHttpClientFactory _httpClientFactory;

    public SettingsRoundtripTest(IHttpClientFactory httpClientFactory) => _httpClientFactory = httpClientFactory;

    public string TestName => "settings-roundtrip";
    public string Description => "Verifies PUT/GET /api/self-improver/settings round-trips a test setting";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "self-improver";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        const string settingKey = "SelfImprover:TestSetting";
        const string settingValue = "test-value-12345";

        try
        {
            using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);

            // Write the test setting
            var putPayload = new Dictionary<string, string> { [settingKey] = settingValue };
            var putResponse = await client.PutAsJsonAsync("/api/self-improver/settings", putPayload, ct);

            if (!putResponse.IsSuccessStatusCode)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"PUT settings returned {(int)putResponse.StatusCode}", sw.Elapsed, null);
            }

            // Read settings back
            var getResponse = await client.GetAsync("/api/self-improver/settings", ct);

            if (!getResponse.IsSuccessStatusCode)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"GET settings returned {(int)getResponse.StatusCode}", sw.Elapsed, null);
            }

            var json = await getResponse.Content.ReadFromJsonAsync<JsonElement>(ct);

            // Search for the test setting in the response
            var found = false;
            if (json.TryGetProperty(settingKey, out var val) &&
                val.GetString() == settingValue)
            {
                found = true;
            }

            // Clean up — reset the test setting to empty
            var cleanupPayload = new Dictionary<string, string> { [settingKey] = "" };
            await client.PutAsJsonAsync("/api/self-improver/settings", cleanupPayload, ct);

            sw.Stop();

            return found
                ? new TestResult(true, TestName, PluginName, Category,
                    "Setting persisted and read back successfully", sw.Elapsed, null)
                : new TestResult(false, TestName, PluginName, Category,
                    $"Setting '{settingKey}' not found or value mismatch in GET response", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            // Best-effort cleanup
            try
            {
                using var cleanupClient = _httpClientFactory.CreateClient(GatewayHttpClients.Self);
                var cleanupPayload = new Dictionary<string, string> { [settingKey] = "" };
                await cleanupClient.PutAsJsonAsync("/api/self-improver/settings", cleanupPayload, CancellationToken.None);
            }
            catch { /* cleanup is best-effort */ }

            return new TestResult(false, TestName, PluginName, Category,
                $"Settings roundtrip failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
