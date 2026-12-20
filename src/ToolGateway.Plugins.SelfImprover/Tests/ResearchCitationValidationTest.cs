using System.Diagnostics;
using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

/// <summary>
/// A sourced summary keeps its model-generated text only when every source reference in it names a retrieved
/// source; any unsupported ID, grouped ID, numeric citation or URL falls back to the retrieved excerpts.
/// </summary>
public sealed class ResearchCitationValidationTest : IPluginTest<SelfImproverPlugin>
{
    public string TestName => "research-citation-validation";
    public string PluginName => "self-improver";
    public string Description => "Sourced summaries with any unsupported source ID or URL fall back to the retrieved excerpts";
    public TestCategory Category => TestCategory.Unit;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        const string url = "https://example.com/evidence";
        const string second = "https://example.com/second";
        var data = DispatchProxy.Create<ISelfImproverDataService, ResearchDataFake>();
        var fetcher = new ResearchFetcherFake();
        using var inference = new ResearchInferenceFake();
        using var service = new SelfImproverService(NullLogger<SelfImproverService>.Instance,
            Options.Create(new SelfImproverConfig { Enabled = true }), data, fetcher, inference);

        async Task ExpectAsync(string answer, bool kept, params string[] urls)
        {
            fetcher.Documents = urls.Select((u, i) => new RetrievedResearchDocument(u, $"Measured value {i}: 42", DateTimeOffset.UtcNow, null)).ToList();
            inference.Answer = answer;
            var response = await service.ResearchAsync(new("topic", [.. urls], "sourced"), ct);
            var expected = kept ? "model_generated" : "retrieved_excerpts";
            if (response.SummaryKind != expected)
                errors.Add($"'{answer}' with {urls.Length} source(s) gave {response.SummaryKind}, expected {expected}");
            else if (!kept && (response.Summary.Contains(answer, StringComparison.Ordinal) || response.Warnings.Count == 0))
                errors.Add($"'{answer}' fell back but kept the generated text or gave no warning");
        }

        // Unsupported references next to a valid one (the review's two cases first).
        await ExpectAsync("Result [S1] HTTPS://other.example/report", false, url);
        await ExpectAsync("Details [S1]. Sources [S1, S9]", false, url);
        await ExpectAsync("Value 42 [S1; S9].", false, url);
        await ExpectAsync("Value 42 [S1-S3].", false, url);
        await ExpectAsync("Value 42 [S1] [s9].", false, url);
        await ExpectAsync("Value 42 [S1] [Source 4].", false, url);
        await ExpectAsync("Value 42 [S1] (S9).", false, url);
        await ExpectAsync("Value 42 [S1] [2].", false, url);
        await ExpectAsync("Value 42 [S1]\u3010S7\u3011", false, url);
        await ExpectAsync("Value 42 [S1], see www.other.example/report", false, url);
        await ExpectAsync("Value 42 [S1] Ftp://other.example/file", false, url);
        await ExpectAsync("Value 42 [S1] http://example.com/evidence", false, url);
        await ExpectAsync("No source is cited here.", false, url);
        await ExpectAsync("Value 42 [S1-S3].", false, url, second);

        // Valid references in the forms the validator accepts.
        await ExpectAsync("The measured value is 42 [S1].", true, url);
        await ExpectAsync("The measured value is 42 [S1, p. 2].", true, url);
        await ExpectAsync("Value 42 (S1).", true, url);
        await ExpectAsync("Value 42 [S1], from HTTPS://EXAMPLE.com/evidence.", true, url);
        await ExpectAsync("Value 42 [S1](https://example.com/evidence)", true, url);
        await ExpectAsync("Value 42 [S1] (see https://example.com/evidence#install)", true, url);
        await ExpectAsync("Amazon S3 holds the value 42 [S1].", true, url);
        await ExpectAsync("Both agree on 42 [S1, S2] and [S1-S2].", true, url, second);

        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Only summaries whose every reference names a retrieved source are kept" : string.Join("; ", errors),
            sw.Elapsed, null);
    }
}
