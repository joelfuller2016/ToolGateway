using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.RxResume.Models;

namespace ToolGateway.Plugins.RxResume.Tests;

/// <summary>
/// Creates a resume, duplicates it, verifies the duplicate, then cleans up both.
/// </summary>
public sealed class ResumeDuplicateTest : IPluginTest<RxResumePlugin>
{
    private readonly RxResumeService _service;
    private readonly RxResumeConfig _config;

    public ResumeDuplicateTest(RxResumeService service, Microsoft.Extensions.Options.IOptions<RxResumeConfig> config)
    {
        _service = service;
        _config = config.Value;
    }

    public string TestName => "resume-duplicate";
    public string Description => "Creates a resume, duplicates it, verifies, then deletes both";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "rxresume";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        if (string.IsNullOrWhiteSpace(_config.ApiKey))
        {
            sw.Stop();
            return new TestResult(true, TestName, PluginName, Category, "SKIPPED: No API key.", sw.Elapsed, null);
        }

        string? originalId = null;
        string? duplicateId = null;
        try
        {
            // Create original
            var original = await _service.CreateResumeAsync(new CreateResumeRequest
            {
                Name = $"_dup_test_original_{DateTime.UtcNow:HHmmss}",
                Tags = ["test"]
            }, ct);

            if (original is null)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category, "Failed to create original", sw.Elapsed, null);
            }
            originalId = original.Id;

            // Duplicate
            var dup = await _service.DuplicateResumeAsync(originalId, new DuplicateResumeRequest
            {
                Name = $"_dup_test_copy_{DateTime.UtcNow:HHmmss}"
            }, ct);

            if (dup is null)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category, "Duplicate returned null", sw.Elapsed, null);
            }
            duplicateId = dup.Id;

            if (duplicateId == originalId)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category, "Duplicate has same ID as original", sw.Elapsed, null);
            }

            sw.Stop();
            return new TestResult(true, TestName, PluginName, Category,
                $"Duplicate test passed: {originalId} → {duplicateId} ({sw.ElapsedMilliseconds}ms)", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category, $"Duplicate test failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
        finally
        {
            // Cleanup
            if (duplicateId is not null) try { await _service.DeleteResumeAsync(duplicateId, ct); } catch { }
            if (originalId is not null) try { await _service.DeleteResumeAsync(originalId, ct); } catch { }
        }
    }
}
