using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

/// <summary>
/// Integration test that exercises full CRUD lifecycle for improvement plans.
/// </summary>
public sealed class PlansCrudTest : IPluginTest<SelfImproverPlugin>
{
    private readonly IHttpClientFactory _httpClientFactory;

    public PlansCrudTest(IHttpClientFactory httpClientFactory) => _httpClientFactory = httpClientFactory;

    public string TestName => "plans-crud";
    public string Description => "Verifies POST/GET/PUT/DELETE lifecycle for /api/self-improver/plans";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "self-improver";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        string? createdId = null;

        try
        {
            using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);

            // CREATE — POST a new plan
            var createPayload = new
            {
                title = "test-crud-plan",
                description = "Integration test plan",
                category = "test",
                priority = "low",
                suggestedActions = new[] { "Action 1" }
            };
            var createResponse = await client.PostAsJsonAsync("/api/self-improver/plans", createPayload, ct);

            if ((int)createResponse.StatusCode != 201)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"POST plans expected 201, got {(int)createResponse.StatusCode}", sw.Elapsed, null);
            }

            var createJson = await createResponse.Content.ReadFromJsonAsync<JsonElement>(ct);

            if (!createJson.TryGetProperty("id", out var idProp))
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "POST plans response missing 'id' field", sw.Elapsed, null);
            }
            createdId = idProp.ToString();

            // READ — GET all plans and verify the new one appears
            var listResponse = await client.GetAsync("/api/self-improver/plans", ct);

            if (!listResponse.IsSuccessStatusCode)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"GET plans returned {(int)listResponse.StatusCode}", sw.Elapsed, null);
            }

            var listJson = await listResponse.Content.ReadFromJsonAsync<JsonElement>(ct);
            var foundAfterCreate = ContainsPlanWithId(listJson, createdId);

            if (!foundAfterCreate)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Plan {createdId} not found in GET plans after creation", sw.Elapsed, null);
            }

            // UPDATE — PUT to change status to approved
            var updatePayload = new { status = "approved" };
            var updateResponse = await client.PutAsJsonAsync($"/api/self-improver/plans/{createdId}", updatePayload, ct);

            if ((int)updateResponse.StatusCode != 204)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"PUT plans/{createdId} expected 204, got {(int)updateResponse.StatusCode}", sw.Elapsed, null);
            }

            // VERIFY UPDATE — GET all plans and check status changed
            var listAfterUpdate = await client.GetAsync("/api/self-improver/plans", ct);
            var listAfterUpdateJson = await listAfterUpdate.Content.ReadFromJsonAsync<JsonElement>(ct);
            var statusUpdated = PlanHasStatus(listAfterUpdateJson, createdId, "approved");

            if (!statusUpdated)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Plan {createdId} status was not updated to 'approved'", sw.Elapsed, null);
            }

            // DELETE — remove the plan
            var deleteResponse = await client.DeleteAsync($"/api/self-improver/plans/{createdId}", ct);

            if ((int)deleteResponse.StatusCode != 204)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"DELETE plans/{createdId} expected 204, got {(int)deleteResponse.StatusCode}", sw.Elapsed, null);
            }

            sw.Stop();

            return new TestResult(true, TestName, PluginName, Category,
                "Plans CRUD lifecycle completed successfully", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();

            // Best-effort cleanup if we created a plan
            if (createdId is not null)
            {
                try
                {
                    using var cleanupClient = _httpClientFactory.CreateClient(GatewayHttpClients.Self);
                    await cleanupClient.DeleteAsync($"/api/self-improver/plans/{createdId}", CancellationToken.None);
                }
                catch { /* cleanup is best-effort */ }
            }

            return new TestResult(false, TestName, PluginName, Category,
                $"Plans CRUD failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }

    private static bool ContainsPlanWithId(JsonElement json, string id)
    {
        if (json.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in json.EnumerateArray())
            {
                if (item.TryGetProperty("id", out var itemId) && itemId.ToString() == id)
                    return true;
            }
        }
        return false;
    }

    private static bool PlanHasStatus(JsonElement json, string id, string expectedStatus)
    {
        if (json.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in json.EnumerateArray())
            {
                if (item.TryGetProperty("id", out var itemId) && itemId.ToString() == id &&
                    item.TryGetProperty("status", out var status) &&
                    string.Equals(status.GetString(), expectedStatus, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        return false;
    }
}
