using System.Diagnostics;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

/// <summary>
/// Source excerpts, including their truncation mark, stay within the configured per-source character limit.
/// </summary>
public sealed class ResearchExcerptBoundsTest : IPluginTest<SelfImproverPlugin>
{
    public string TestName => "research-excerpt-bounds";
    public string PluginName => "self-improver";
    public string Description => "Sourced research excerpts never exceed MaxResearchSourceChars or its hard ceiling";
    public TestCategory Category => TestCategory.Unit;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        void Check(bool value, string message) { if (!value) errors.Add(message); }
        const string url = "https://example.com/evidence";

        async Task<(string Excerpt, string Body)> ExcerptAsync(string document, int maxChars)
        {
            var data = DispatchProxy.Create<ISelfImproverDataService, ResearchDataFake>();
            var fetcher = new ResearchFetcherFake { Documents = [new(url, document, DateTimeOffset.UtcNow, null)] };
            using var inference = new ResearchInferenceFake();
            using var service = new SelfImproverService(NullLogger<SelfImproverService>.Instance,
                Options.Create(new SelfImproverConfig { Enabled = true, MaxResearchSourceChars = maxChars }), data, fetcher, inference);
            var response = await service.ResearchAsync(new("topic", [url], "sourced"), ct);
            return (response.Sources.Single().Excerpt, inference.LastBody);
        }

        var (cut, body) = await ExcerptAsync(new string('a', 800), 500);
        Check(cut.Length <= 500, $"An 800-character source with a 500-character limit produced a {cut.Length}-character excerpt");
        Check(cut.EndsWith("...", StringComparison.Ordinal), "A shortened excerpt lost its truncation mark");
        Check(!body.Contains(new string('a', 498), StringComparison.Ordinal), "Inference received more source text than the limit allows");

        var (exact, _) = await ExcerptAsync(new string('b', 500), 500);
        Check(exact == new string('b', 500), "A source exactly at the limit was changed");

        var (ceiling, _) = await ExcerptAsync(new string('c', 13000), 50000);
        Check(ceiling.Length <= 12000, $"The 12000-character hard ceiling produced a {ceiling.Length}-character excerpt");

        // The cut lands inside a surrogate pair: the excerpt must stay well-formed UTF-16.
        var (emoji, _) = await ExcerptAsync(new string('d', 496) + "\U0001F600" + new string('e', 300), 500);
        Check(emoji.Length <= 500, $"A cut at a surrogate pair produced a {emoji.Length}-character excerpt");
        Check(!emoji.EnumerateRunes().Contains(Rune.ReplacementChar), "Truncation split a surrogate pair");

        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Excerpts stay within the configured character ceiling" : string.Join("; ", errors), sw.Elapsed, null);
    }
}
