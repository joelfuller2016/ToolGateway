using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

/// <summary>
/// Integration test that exercises full CRUD lifecycle for skills.
/// </summary>
public sealed class SkillsCrudTest : IPluginTest<SelfImproverPlugin>
{
    private readonly IHttpClientFactory _httpClientFactory;

    public SkillsCrudTest(IHttpClientFactory httpClientFactory) => _httpClientFactory = httpClientFactory;

    public string TestName => "skills-crud";
    public string Description => "Verifies POST/GET/DELETE lifecycle for /api/self-improver/skills";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "self-improver";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        string? createdId = null;

        try
        {
            using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);

            // CREATE — POST a new skill
            var createPayload = new
            {
                skillName = "test-crud-skill",
                promptTemplate = "Test template {{input}}",
                description = "Integration test skill"
            };
            var createResponse = await client.PostAsJsonAsync("/api/self-improver/skills", createPayload, ct);

            if ((int)createResponse.StatusCode != 201)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"POST skills expected 201, got {(int)createResponse.StatusCode}", sw.Elapsed, null);
            }

            var createJson = await createResponse.Content.ReadFromJsonAsync<JsonElement>(ct);

            if (!createJson.TryGetProperty("id", out var idProp))
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "POST skills response missing 'id' field", sw.Elapsed, null);
            }
            createdId = idProp.ToString();

            // READ — GET all skills and verify the new one appears
            var listResponse = await client.GetAsync("/api/self-improver/skills", ct);

            if (!listResponse.IsSuccessStatusCode)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"GET skills returned {(int)listResponse.StatusCode}", sw.Elapsed, null);
            }

            var listJson = await listResponse.Content.ReadFromJsonAsync<JsonElement>(ct);
            var foundAfterCreate = ContainsSkillWithId(listJson, createdId);

            if (!foundAfterCreate)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Skill {createdId} not found in GET skills after creation", sw.Elapsed, null);
            }

            // DELETE — remove the skill
            var deleteResponse = await client.DeleteAsync($"/api/self-improver/skills/{createdId}", ct);

            if ((int)deleteResponse.StatusCode != 204)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"DELETE skills/{createdId} expected 204, got {(int)deleteResponse.StatusCode}", sw.Elapsed, null);
            }

            // VERIFY DELETED — GET all skills and confirm it is gone
            var listAfterDelete = await client.GetAsync("/api/self-improver/skills", ct);
            var listAfterDeleteJson = await listAfterDelete.Content.ReadFromJsonAsync<JsonElement>(ct);
            var foundAfterDelete = ContainsSkillWithId(listAfterDeleteJson, createdId);

            sw.Stop();

            return foundAfterDelete
                ? new TestResult(false, TestName, PluginName, Category,
                    $"Skill {createdId} still present after DELETE", sw.Elapsed, null)
                : new TestResult(true, TestName, PluginName, Category,
                    "Skills CRUD lifecycle completed successfully", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();

            // Best-effort cleanup if we created a skill
            if (createdId is not null)
            {
                try
                {
                    using var cleanupClient = _httpClientFactory.CreateClient(GatewayHttpClients.Self);
                    await cleanupClient.DeleteAsync($"/api/self-improver/skills/{createdId}", CancellationToken.None);
                }
                catch { /* cleanup is best-effort */ }
            }

            return new TestResult(false, TestName, PluginName, Category,
                $"Skills CRUD failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }

    private static bool ContainsSkillWithId(JsonElement json, string id)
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
}
