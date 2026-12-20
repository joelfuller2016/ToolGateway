using System.Diagnostics;
using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.SelfImprover.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

/// <summary>
/// With the plugin disabled (the shipped default), research still answers with the disabled provenance response in
/// both modes, before any workflow budget, source retrieval, cache read or inference; an unknown mode is still refused.
/// </summary>
public sealed class ResearchDisabledResponseTest : IPluginTest<SelfImproverPlugin>
{
    public string TestName => "research-disabled-response";
    public string PluginName => "self-improver";
    public string Description => "A disabled plugin answers research with the disabled provenance response instead of an error";
    public TestCategory Category => TestCategory.Unit;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        const string url = "https://example.com/evidence";
        var data = DispatchProxy.Create<ISelfImproverDataService, ResearchDataFake>();
        var state = (ResearchDataFake)(object)data;
        var fetcher = new ResearchFetcherFake { Documents = [new(url, "Measured value: 42", DateTimeOffset.UtcNow, null)] };
        using var inference = new ResearchInferenceFake();

        foreach (var (name, config) in new (string, SelfImproverConfig)[]
                 {
                     ("default configuration", new SelfImproverConfig()),
                     ("plugin disabled with research on", new SelfImproverConfig { Enabled = false, EnableResearch = true })
                 })
        {
            using var service = new SelfImproverService(NullLogger<SelfImproverService>.Instance, Options.Create(config), data, fetcher, inference);
            foreach (var request in new ResearchRequest[] { new("topic", null), new("topic", [url], "sourced") })
            {
                try
                {
                    var response = await service.ResearchAsync(request, ct);
                    if (response is not { RetrievalStatus: "disabled", SummaryKind: "none", FromCache: false } || response.Mode != request.Mode ||
                        response.Query != request.Query || response.Results.Count != 0 || response.Sources.Count != 0)
                    {
                        errors.Add($"{name}, {request.Mode}: got mode {response.Mode}, retrieval {response.RetrievalStatus}, " +
                                   $"summary {response.SummaryKind}, {response.Results.Count} result(s), {response.Sources.Count} source(s)");
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    errors.Add($"{name}, {request.Mode}: the disabled response became {ex.GetType().Name} '{ex.Message}'");
                }
            }

            // An unknown mode is a request error whatever the plugin's state.
            try
            {
                await service.ResearchAsync(new("topic", null, "web"), ct);
                errors.Add($"{name}: an unknown research mode was accepted");
            }
            catch (InvalidOperationException)
            {
                // expected
            }
        }

        if (fetcher.Calls != 0 || inference.Calls != 0 || state.CacheReads != 0 || state.Logs.Count != 0)
        {
            errors.Add($"Disabled research fetched {fetcher.Calls} time(s), called inference {inference.Calls} time(s), " +
                       $"read the cache {state.CacheReads} time(s) and logged {state.Logs.Count} operation(s)");
        }

        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "A disabled plugin answers research with the disabled provenance response" : string.Join("; ", errors),
            sw.Elapsed, null);
    }
}
