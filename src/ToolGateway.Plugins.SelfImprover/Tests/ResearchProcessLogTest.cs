using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.SelfImprover.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

/// <summary>
/// Every sourced research outcome (retrieved, partial, fallback and failed) records one "research" process log
/// entry with its duration, model usage and counts, but no retrieved source text, URLs or backend error details.
/// </summary>
public sealed class ResearchProcessLogTest : IPluginTest<SelfImproverPlugin>
{
    public string TestName => "research-process-log";
    public string PluginName => "self-improver";
    public string Description => "Sourced research outcomes are recorded in the process log without evidence or backend details";
    public TestCategory Category => TestCategory.Unit;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        const string url = "https://example.com/evidence";
        const string missing = "https://example.com/missing";
        const string evidence = "Measured value: 42 (raw evidence marker)";
        string[] forbidden = ["raw evidence marker", "example.com", "10.0.0.5", "token=abc123", "upstream secret"];

        var data = DispatchProxy.Create<ISelfImproverDataService, ResearchDataFake>();
        var state = (ResearchDataFake)(object)data;
        var config = Options.Create(new SelfImproverConfig { Enabled = true, DefaultModel = "test-model" });
        var fetcher = new ResearchFetcherFake { Documents = [new(url, evidence, DateTimeOffset.UtcNow, null)] };
        using var inference = new ResearchInferenceFake { Answer = "The measured value is 42 [S1]." };
        using var service = new SelfImproverService(NullLogger<SelfImproverService>.Instance, config, data, fetcher, inference);

        async Task<object?[]?> EntryAsync(string name, SelfImproverService target, ResearchRequest request)
        {
            var before = state.Logs.Count;
            try { await target.ResearchAsync(request, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { /* the entry is checked either way */ }
            var added = state.Logs.Skip(before).ToList();
            if (added.Count != 1)
            {
                errors.Add($"{name}: expected one process log entry, got {added.Count}");
                return null;
            }
            var entry = added[0];
            var text = string.Join("|", entry[3], entry[4], entry[10], entry[11]);
            foreach (var leak in forbidden.Where(f => text.Contains(f, StringComparison.Ordinal)))
                errors.Add($"{name}: the process log kept '{leak}'");
            if ((string?)entry[0] != "research" || (string?)entry[3] != "topic")
                errors.Add($"{name}: recorded as '{entry[0]}' with input '{entry[3]}'");
            return entry;
        }

        void Expect(string name, object?[]? entry, bool success, string? error, string? model, int tokens, params string[] metadata)
        {
            if (entry is null) return;
            if ((bool)entry[9]! != success || (string?)entry[10] != error || (string?)entry[7] != model || (int)entry[6]! != tokens)
                errors.Add($"{name}: success={entry[9]}, error={entry[10]}, model={entry[7]}, tokens={entry[6]}");
            foreach (var part in metadata.Where(m => !((string?)entry[11] ?? "").Contains(m, StringComparison.Ordinal)))
                errors.Add($"{name}: metadata '{entry[11]}' lacks '{part}'");
        }

        var retrieved = await EntryAsync("retrieved", service, new("topic", [url], "sourced"));
        Expect("retrieved", retrieved, true, null, "test-model", 10, "mode=sourced", "retrieval=retrieved", "summary=model_generated", "sources=1/1");
        if (retrieved is not null && (string?)retrieved[4] != "The measured value is 42 [S1].")
            errors.Add($"retrieved: output '{retrieved[4]}' is not the checked model summary");

        inference.Answer = "An invented result [S9].";
        var fallback = await EntryAsync("unsupported citation", service, new("topic", [url], "sourced"));
        Expect("unsupported citation", fallback, true, null, "test-model", 10, "retrieval=retrieved", "summary=retrieved_excerpts");
        if (fallback is not null && (string?)fallback[4] != "retrieved-excerpts")
            errors.Add($"unsupported citation: output '{fallback[4]}' instead of a status");

        inference.Answer = "The measured value is 42 [S1].";
        var partial = await EntryAsync("partial", service, new("topic", [url, missing], "sourced"));
        Expect("partial", partial, true, null, "test-model", 10, "retrieval=partial", "summary=model_generated", "sources=1/2");

        using var failingInference = new ScriptedInferenceHandler
        {
            Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
            { Content = new StringContent("upstream secret detail", Encoding.UTF8, "text/plain") })
        };
        using (var inferenceDown = new SelfImproverService(NullLogger<SelfImproverService>.Instance, config, data, fetcher, failingInference))
        {
            var down = await EntryAsync("inference failure", inferenceDown, new("topic", [url], "sourced"));
            Expect("inference failure", down, true, null, "test-model", 0, "retrieval=retrieved", "summary=retrieved_excerpts");
        }

        fetcher.Documents = [new(url, null, DateTimeOffset.UtcNow, "fetch_failed")];
        var calls = inference.Calls;
        var failed = await EntryAsync("retrieval failed", service, new("topic", [url], "sourced"));
        Expect("retrieval failed", failed, false, "retrieval_failed", null, 0, "retrieval=failed", "summary=none", "sources=0/1");
        if (inference.Calls != calls) errors.Add("retrieval failed: inference was called");

        using (var unconfigured = new SelfImproverService(NullLogger<SelfImproverService>.Instance, config, data, null, inference))
        {
            var none = await EntryAsync("retrieval not configured", unconfigured, new("topic", [url], "sourced"));
            Expect("retrieval not configured", none, false, "retrieval_unavailable", null, 0, "retrieval=failed");
        }

        using (var broken = new SelfImproverService(NullLogger<SelfImproverService>.Instance, config, data, new ThrowingResearchRetriever(), inference))
        {
            var thrown = await EntryAsync("retriever exception", broken, new("topic", [url], "sourced"));
            Expect("retriever exception", thrown, false, "retrieval_error", null, 0, "retrieval=error", "sources=0/1");
        }

        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Each sourced research outcome is recorded once, with counts and no evidence or backend details" : string.Join("; ", errors),
            sw.Elapsed, null);
    }
}

/// <summary>Retriever whose failure message carries backend details that must stay out of the process log.</summary>
internal sealed class ThrowingResearchRetriever : IResearchSourceRetriever
{
    public Task<IReadOnlyList<RetrievedResearchDocument>> RetrieveAsync(IReadOnlyList<string> urls, CancellationToken ct) =>
        throw new InvalidOperationException("fetch backend http://10.0.0.5:8080 rejected token=abc123");
}
