using System.Diagnostics;
using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

/// <summary>
/// The research switch saved on the settings page applies to the next request in both modes, before any source
/// retrieval, cache read or inference, while startup configuration remains a hard disable.
/// </summary>
public sealed class ResearchSettingsToggleTest : IPluginTest<SelfImproverPlugin>
{
    public string TestName => "research-settings-toggle";
    public string PluginName => "self-improver";
    public string Description => "Turning research off in saved settings stops the next request before retrieval or inference";
    public TestCategory Category => TestCategory.Unit;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        void Check(bool value, string message) { if (!value) errors.Add(message); }
        const string url = "https://example.com/evidence";
        var data = DispatchProxy.Create<ISelfImproverDataService, ResearchDataFake>();
        var state = (ResearchDataFake)(object)data;
        var fetcher = new ResearchFetcherFake { Documents = [new(url, "Measured value: 42", DateTimeOffset.UtcNow, null)] };
        using var inference = new ResearchInferenceFake();
        using var service = new SelfImproverService(NullLogger<SelfImproverService>.Instance,
            Options.Create(new SelfImproverConfig { Enabled = true }), data, fetcher, inference);

        // Off in saved settings while the startup configuration leaves research on.
        state.Settings = new() { ["SelfImprover:EnableResearch"] = "false" };
        var sourcedOff = await service.ResearchAsync(new("topic", [url], "sourced"), ct);
        var summaryOff = await service.ResearchAsync(new("topic", null), ct);
        Check(sourcedOff.RetrievalStatus == "disabled" && summaryOff.RetrievalStatus == "disabled",
            $"Research ran with the saved switch off ({sourcedOff.RetrievalStatus}, {summaryOff.RetrievalStatus})");
        Check(fetcher.Calls == 0 && inference.Calls == 0 && state.CacheReads == 0,
            $"Saved switch off still fetched {fetcher.Calls} time(s), called inference {inference.Calls} time(s), read the cache {state.CacheReads} time(s)");

        // Turned back on: the very next request sees it, with no settings-cache delay.
        state.Settings = new() { ["SelfImprover:EnableResearch"] = "true" };
        var fetches = fetcher.Calls;
        var on = await service.ResearchAsync(new("topic", [url], "sourced"), ct);
        Check(on.RetrievalStatus == "retrieved" && fetcher.Calls == fetches + 1, "Turning research on did not apply to the next request");

        // Off again in the forms the settings API accepts; like the settings page, anything but "true" is off.
        foreach (var value in new[] { "False", " false ", "0", "off" })
        {
            state.Settings = new() { ["SelfImprover:EnableResearch"] = value };
            fetches = fetcher.Calls;
            var response = await service.ResearchAsync(new("topic", [url], "sourced"), ct);
            Check(response.RetrievalStatus == "disabled" && fetcher.Calls == fetches, $"Saved value '{value}' did not turn research off");
        }

        // Without a saved switch, the startup configuration decides.
        state.Settings = [];
        fetches = fetcher.Calls;
        var defaulted = await service.ResearchAsync(new("topic", [url], "sourced"), ct);
        Check(defaulted.RetrievalStatus == "retrieved" && fetcher.Calls == fetches + 1, "Research without a saved switch did not follow configuration");

        // Startup configuration stays a hard disable even when the saved switch is on.
        using var hardOff = new SelfImproverService(NullLogger<SelfImproverService>.Instance,
            Options.Create(new SelfImproverConfig { Enabled = true, EnableResearch = false }), data, fetcher, inference);
        state.Settings = new() { ["SelfImprover:EnableResearch"] = "true" };
        fetches = fetcher.Calls;
        var configOff = await hardOff.ResearchAsync(new("topic", [url], "sourced"), ct);
        Check(configOff.RetrievalStatus == "disabled" && fetcher.Calls == fetches, "The saved switch overrode a startup disable");

        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "The saved research switch stops the next request; configuration stays a hard disable" : string.Join("; ", errors),
            sw.Elapsed, null);
    }
}
