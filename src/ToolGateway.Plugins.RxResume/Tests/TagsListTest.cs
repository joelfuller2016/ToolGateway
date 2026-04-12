using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.RxResume.Tests;

public sealed class TagsListTest : IPluginTest<RxResumePlugin>
{
    private readonly RxResumeService _service;
    private readonly RxResumeConfig _config;

    public TagsListTest(RxResumeService service, Microsoft.Extensions.Options.IOptions<RxResumeConfig> config)
    {
        _service = service;
        _config = config.Value;
    }

    public string TestName => "tags-list";
    public string Description => "Lists all resume tags via GET /api/openapi/resumes/tags";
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

        try
        {
            var tags = await _service.ListTagsAsync(ct);
            sw.Stop();
            return new TestResult(true, TestName, PluginName, Category,
                $"Tags endpoint returned {tags.Count} tag(s){(tags.Count > 0 ? $": {string.Join(", ", tags.Take(5))}" : "")}", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category, $"Tags list failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
