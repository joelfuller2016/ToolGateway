using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.RxResume.Models;

namespace ToolGateway.Plugins.RxResume.Tests;

/// <summary>
/// Creates a test resume, verifies it exists, then deletes it.
/// This is a full round-trip integration test exercising real API calls.
/// </summary>
public sealed class ResumeCreateDeleteTest : IPluginTest<RxResumePlugin>
{
    private readonly RxResumeService _service;
    private readonly RxResumeConfig _config;

    public ResumeCreateDeleteTest(RxResumeService service, Microsoft.Extensions.Options.IOptions<RxResumeConfig> config)
    {
        _service = service;
        _config = config.Value;
    }

    public string TestName => "resume-create-delete";
    public string Description => "Creates a test resume, verifies it, then deletes it (full CRUD round-trip)";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "rxresume";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        if (string.IsNullOrWhiteSpace(_config.ApiKey))
        {
            sw.Stop();
            return new TestResult(true, TestName, PluginName, Category,
                "SKIPPED: No API key configured.", sw.Elapsed, null);
        }

        string? createdId = null;
        try
        {
            // 1. Create
            var created = await _service.CreateResumeAsync(new CreateResumeRequest
            {
                Name = $"_test_toolgateway_{DateTime.UtcNow:yyyyMMddHHmmss}",
                Slug = $"test-tg-{Guid.NewGuid():N}"[..20],
                Tags = ["test", "toolgateway"]
            }, ct);

            if (created is null)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "Create returned null — API key may be invalid", sw.Elapsed, null);
            }

            createdId = created.Id;

            // 2. Verify exists
            var fetched = await _service.GetResumeAsync(createdId, ct);
            if (fetched is null)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Created resume {createdId} but GET returned null", sw.Elapsed, null);
            }

            if (fetched.Name != created.Name)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Name mismatch: created '{created.Name}' but got '{fetched.Name}'", sw.Elapsed, null);
            }

            // 3. Delete
            var deleted = await _service.DeleteResumeAsync(createdId, ct);
            if (!deleted)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Delete returned false for {createdId}", sw.Elapsed, null);
            }

            // 4. Verify deleted
            var afterDelete = await _service.GetResumeAsync(createdId, ct);
            if (afterDelete is not null)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    $"Resume {createdId} still exists after delete", sw.Elapsed, null);
            }

            sw.Stop();
            return new TestResult(true, TestName, PluginName, Category,
                $"Full CRUD round-trip passed: create→get→delete→verify ({sw.ElapsedMilliseconds}ms)", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            // Cleanup on failure
            if (createdId is not null)
            {
                try { await _service.DeleteResumeAsync(createdId, ct); } catch { }
            }

            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"CRUD test failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
