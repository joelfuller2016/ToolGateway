using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

public sealed class MemoryCrudTest : IPluginTest<SelfImproverPlugin>
{
    private readonly IHttpClientFactory _httpClientFactory;
    public MemoryCrudTest(IHttpClientFactory httpClientFactory) => _httpClientFactory = httpClientFactory;

    public string TestName => "memory-crud";
    public string Description => "Creates, reads, and deletes a memory entry to verify full CRUD lifecycle";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "self-improver";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var client = _httpClientFactory.CreateClient(GatewayHttpClients.Self);

            // CREATE
            var createPayload = new
            {
                category = "test-category",
                key = "test-key-crud",
                value = "test-value",
                confidence = 0.95,
                source = "integration-test"
            };
            var createResponse = await client.PostAsJsonAsync("/api/self-improver/memory", createPayload, ct);
            if ((int)createResponse.StatusCode != 201)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Expected 201 on create, got {(int)createResponse.StatusCode}", sw.Elapsed, null);
            }

            // READ — get the created entry with its ID
            var readResponse = await client.GetAsync(
                "/api/self-improver/memory?category=test-category&key=test-key-crud", ct);
            if (!readResponse.IsSuccessStatusCode)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Expected 200 on read, got {(int)readResponse.StatusCode}", sw.Elapsed, null);
            }

            var readBody = await readResponse.Content.ReadFromJsonAsync<JsonElement>(ct);
            long id = 0;
            if (readBody.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in readBody.EnumerateArray())
                {
                    if (entry.TryGetProperty("key", out var k) && k.GetString() == "test-key-crud")
                    {
                        id = entry.GetProperty("id").GetInt64();
                        break;
                    }
                }
            }

            if (id == 0)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "Created entry not found in read response", sw.Elapsed, null);
            }

            // DELETE
            var deleteResponse = await client.DeleteAsync($"/api/self-improver/memory/{id}", ct);
            if ((int)deleteResponse.StatusCode != 204)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Expected 204 on delete, got {(int)deleteResponse.StatusCode}", sw.Elapsed, null);
            }

            // VERIFY GONE
            var verifyResponse = await client.GetAsync(
                "/api/self-improver/memory?category=test-category&key=test-key-crud", ct);
            var verifyBody = await verifyResponse.Content.ReadAsStringAsync(ct);
            if (verifyBody.Contains("test-key-crud"))
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "Entry still present after delete", sw.Elapsed, null);
            }

            sw.Stop();
            return new TestResult(true, TestName, PluginName, Category,
                $"Memory CRUD lifecycle passed (id={id})", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
