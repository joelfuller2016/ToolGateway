using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.SelfImprover.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

public sealed class ResearchProvenanceTest : IPluginTest<SelfImproverPlugin>
{
    public string TestName => "research-provenance";
    public string PluginName => "self-improver";
    public string Description => "Sourced requests never reuse generated caches or invent evidence after retrieval failure";
    public TestCategory Category => TestCategory.Unit;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        void Check(bool value, string message) { if (!value) errors.Add(message); }
        var data = DispatchProxy.Create<ISelfImproverDataService, ResearchDataFake>();
        var state = (ResearchDataFake)(object)data;
        var fetcher = new ResearchFetcherFake();
        using var inference = new ResearchInferenceFake();
        using var service = new SelfImproverService(NullLogger<SelfImproverService>.Instance,
            Options.Create(new SelfImproverConfig { Enabled = true }), data, fetcher, inference);
        const string url = "https://example.com/evidence";

        var failed = await service.ResearchAsync(new("topic", [url], "sourced"), ct);
        Check(failed.RetrievalStatus == "failed" && failed.Sources.Count == 0, "Retrieval failure presented evidence");
        Check(inference.Calls == 0 && state.CacheReads == 0, "Failed sourced request used inference or generated cache");

        fetcher.Documents = [new(url, "Measured value: 42", DateTimeOffset.UtcNow, null)];
        inference.Answer = "The measured value is 42 [S1].";
        var good = await service.ResearchAsync(new("topic", [url], "sourced"), ct);
        Check(good.RetrievalStatus == "retrieved" && good.Sources.Single().Url == url, "Retrieved source identity lost");
        Check(good.SummaryKind == "model_generated" && !good.FromCache, "Sourced response misclassified");
        Check(inference.LastBody.Contains("Measured value: 42"), "Retrieved evidence not sent to inference");

        inference.Answer = "An invented result [S9] https://unretrieved.example/report";
        var invalid = await service.ResearchAsync(new("topic", [url, "https://example.com/missing"], "sourced"), ct);
        Check(invalid.SummaryKind == "retrieved_excerpts" && invalid.RetrievalStatus == "partial", "Unsupported citations or missing source not handled");
        Check(!invalid.Summary.Contains("unretrieved.example") && invalid.Warnings.Count > 0, "Invented citations escaped fallback");

        var cached = await service.ResearchAsync(new("topic", null), ct);
        Check(cached.Mode == "model_summary" && cached.RetrievalStatus == "not_requested" && cached.Sources.Count == 0,
            "Legacy generated cache presented as retrieved research");
        Check(cached.FromCache && state.CacheReads == 1, "Generated cache lookup changed unexpectedly");
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        try { await service.ResearchAsync(new("topic", [url], "sourced"), cancelled.Token); errors.Add("Cancellation was swallowed"); }
        catch (OperationCanceledException) { }
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Research evidence, cache modes, failures and citations remain distinct" : string.Join("; ", errors), sw.Elapsed, null);
    }
}

public class ResearchDataFake : DispatchProxy
{
    public int CacheReads { get; private set; }
    public Dictionary<string, string> Settings { get; set; } = [];
    public List<object?[]> Logs { get; } = [];
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name == "GetSettingsAsync") return Task.FromResult(new Dictionary<string, string>(Settings));
        if (method.Name is "SearchResearchAsync" or "GetCachedResearchAsync")
        {
            CacheReads++;
            return Task.FromResult(new List<ResearchResultDto> { new(1, "topic", "zerorouter", "Old generated summary", 1, DateTime.UtcNow) });
        }
        if (method.Name == "LogProcessAsync") { Logs.Add(args!); return Task.CompletedTask; }
        if (method.Name == "SaveResearchAsync") return Task.FromResult(2);
        throw new InvalidOperationException("Unexpected data operation in provenance test");
    }
}

internal sealed class ResearchFetcherFake : IResearchSourceRetriever
{
    public IReadOnlyList<RetrievedResearchDocument> Documents { get; set; } = [];
    public int Calls { get; private set; }
    public Task<IReadOnlyList<RetrievedResearchDocument>> RetrieveAsync(IReadOnlyList<string> urls, CancellationToken ct)
    { ct.ThrowIfCancellationRequested(); Calls++; return Task.FromResult(Documents); }
}

internal sealed class ResearchInferenceFake : HttpMessageHandler
{
    public int Calls { get; private set; }
    public string Answer { get; set; } = "Summary [S1]";
    public string LastBody { get; private set; } = "";
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Calls++;
        LastBody = await request.Content!.ReadAsStringAsync(ct);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new
        { choices = new[] { new { message = new { content = Answer } } }, usage = new { total_tokens = 10 } }), Encoding.UTF8, "application/json") };
    }
}
