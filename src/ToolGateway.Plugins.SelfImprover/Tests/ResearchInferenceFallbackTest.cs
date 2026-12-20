using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

/// <summary>
/// After a successful retrieval, any inference failure (an empty or malformed completion as well as transport
/// errors and timeouts) returns the retrieved excerpts; only caller cancellation propagates.
/// </summary>
public sealed class ResearchInferenceFallbackTest : IPluginTest<SelfImproverPlugin>
{
    public string TestName => "research-inference-fallback";
    public string PluginName => "self-improver";
    public string Description => "Invalid, empty or failed inference after retrieval returns the retrieved excerpts";
    public TestCategory Category => TestCategory.Unit;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        const string url = "https://example.com/evidence";
        var data = DispatchProxy.Create<ISelfImproverDataService, ResearchDataFake>();
        var fetcher = new ResearchFetcherFake { Documents = [new(url, "Measured value: 42", DateTimeOffset.UtcNow, null)] };
        using var inference = new ScriptedInferenceHandler();
        using var service = new SelfImproverService(NullLogger<SelfImproverService>.Instance,
            Options.Create(new SelfImproverConfig { Enabled = true }), data, fetcher, inference);

        static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

        var cases = new (string Name, Func<HttpResponseMessage> Respond)[]
        {
            ("empty completion", () => Json("""{"choices":[{"message":{"content":""}}]}""")),
            ("blank completion", () => Json("""{"choices":[{"message":{"content":"   "}}]}""")),
            ("non-JSON body", () => Json("<html>bad gateway</html>")),
            ("no choices", () => Json("""{"choices":[]}""")),
            ("error object instead of choices", () => Json("""{"error":{"message":"rate limited"}}""")),
            ("non-string content", () => Json("""{"choices":[{"message":{"content":42}}]}""")),
            ("non-numeric usage", () => Json("""{"choices":[{"message":{"content":"Value 42 [S1]."}}],"usage":{"total_tokens":"many"}}""")),
            ("HTTP 500", () => Json("""{"error":"boom"}""", HttpStatusCode.InternalServerError)),
            ("timeout", () => throw new TaskCanceledException("The request timed out."))
        };

        foreach (var (name, respond) in cases)
        {
            inference.Respond = (_, _) => Task.FromResult(respond());
            try
            {
                var response = await service.ResearchAsync(new("topic", [url], "sourced"), ct);
                if (response.SummaryKind != "retrieved_excerpts" || response.RetrievalStatus != "retrieved" ||
                    response.Sources.Count != 1 || !response.Summary.Contains("Measured value: 42", StringComparison.Ordinal) ||
                    !response.Warnings.Any(w => w.Contains("Summary generation failed", StringComparison.Ordinal)))
                {
                    errors.Add($"{name}: got {response.SummaryKind}/{response.RetrievalStatus} with {response.Sources.Count} source(s)");
                }
            }
            catch (Exception ex)
            {
                errors.Add($"{name}: retrieved evidence was lost to {ex.GetType().Name}");
            }
        }

        // Caller cancellation during inference still propagates instead of returning excerpts.
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        inference.Respond = (_, token) =>
        {
            caller.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(Json("""{"choices":[{"message":{"content":"Value 42 [S1]."}}]}"""));
        };
        try
        {
            await service.ResearchAsync(new("topic", [url], "sourced"), caller.Token);
            errors.Add("Caller cancellation during inference was swallowed");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }

        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Inference failures after retrieval return the retrieved excerpts" : string.Join("; ", errors),
            sw.Elapsed, null);
    }
}

/// <summary>Inference endpoint stand-in whose response each test step sets.</summary>
internal sealed class ScriptedInferenceHandler : HttpMessageHandler
{
    public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Respond { get; set; } =
        (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Respond(request, ct);
}
