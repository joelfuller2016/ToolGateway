using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.RxResume.Models;

namespace ToolGateway.Plugins.RxResume.Tests;

/// <summary>
/// Creates a resume, exports it as PDF, verifies the URL is returned, then cleans up.
/// This is the most critical test — validates the full Browserless rendering pipeline.
/// </summary>
public sealed class PdfExportTest : IPluginTest<RxResumePlugin>
{
    private readonly RxResumeService _service;
    private readonly RxResumeConfig _config;

    public PdfExportTest(RxResumeService service, Microsoft.Extensions.Options.IOptions<RxResumeConfig> config)
    {
        _service = service;
        _config = config.Value;
    }

    public string TestName => "pdf-export";
    public string Description => "Creates a resume, exports as PDF, verifies URL returned, then cleans up";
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

        string? resumeId = null;
        try
        {
            // Create a test resume
            var resume = await _service.CreateResumeAsync(new CreateResumeRequest
            {
                Name = $"_pdf_test_{DateTime.UtcNow:HHmmss}",
                Tags = ["test", "pdf"]
            }, ct);

            if (resume is null)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category, "Failed to create test resume", sw.Elapsed, null);
            }
            resumeId = resume.Id;

            // Export as PDF
            var pdf = await _service.ExportPdfAsync(resumeId, ct);
            sw.Stop();

            if (pdf is null)
            {
                return new TestResult(false, TestName, PluginName, Category,
                    "PDF export returned null — Browserless may not be running", sw.Elapsed, null);
            }

            if (string.IsNullOrWhiteSpace(pdf.Url))
            {
                return new TestResult(false, TestName, PluginName, Category,
                    "PDF export returned empty URL", sw.Elapsed, null);
            }

            return new TestResult(true, TestName, PluginName, Category,
                $"PDF exported successfully ({sw.ElapsedMilliseconds}ms): {pdf.Url[..Math.Min(80, pdf.Url.Length)]}...", sw.Elapsed, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"PDF export test failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
        finally
        {
            if (resumeId is not null) try { await _service.DeleteResumeAsync(resumeId, ct); } catch { }
        }
    }
}
