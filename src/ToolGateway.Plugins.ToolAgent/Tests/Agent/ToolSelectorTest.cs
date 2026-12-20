using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Agent;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.Tests.Agent;

/// <summary>
/// Verifies tool selection: embedding ranking with cached tool vectors, always-included tools,
/// keyword fallback when embeddings fail or are not configured, and vector helpers.
/// </summary>
public sealed class ToolSelectorTest : IPluginTest<ToolAgentPlugin>
{
    private static readonly string[] Axes = ["time", "web", "file", "github", "memory", "math"];

    public string TestName => "agent-tool-selector";
    public string Description => "Ranks tools by embedding similarity with caching, honors always-include, and falls back to keywords";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => ToolAgentPlugin.PluginName;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        void Check(bool condition, string failure)
        {
            if (!condition) errors.Add(failure);
        }

        ToolDescriptor[] tools =
        [
            Tool("fs__read_file", "Read a file from disk"),
            Tool("fs__write_file", "Write a file to disk"),
            Tool("web__search", "Search the web"),
            Tool("web__fetch", "Fetch a web page"),
            Tool("time__get_current_time", "Get the current time in a timezone"),
            Tool("github__create_issue", "Create a GitHub issue"),
            Tool("github__search_code", "Search GitHub code"),
            Tool("memory__store", "Store a memory"),
            Tool("memory__recall", "Recall a memory"),
            Tool("math__calculate", "Calculate a math expression")
        ];

        // 1. Embedding ranking + always-include + single batched call
        var embeddings = new FakeEmbeddingClient(Embed);
        var selector = Selector(embeddings, o => { o.MaxToolsPerRequest = 3; o.AlwaysIncludeTools = ["math__calculate"]; });
        var first = await selector.SelectAsync(tools, "what time is it in Tokyo", ct);
        var firstNames = first.Tools.Select(t => t.Name).ToList();
        Check(first.Method == "embedding", $"1: method was '{first.Method}'");
        Check(firstNames.Count == 3, $"1: selected {firstNames.Count} tools, expected 3");
        Check(firstNames.Count >= 2 && firstNames[0] == "math__calculate" && firstNames[1] == "time__get_current_time",
            $"1: selection order was [{string.Join(", ", firstNames)}]");
        Check(embeddings.Calls == 1 && embeddings.Inputs.Count == 11, $"1: expected one call with 11 inputs, got {embeddings.Calls} call(s), {embeddings.Inputs.Count} inputs");

        // 2. Cached tool vectors: only the query is embedded next time
        var second = await selector.SelectAsync(tools, "search the web for news", ct);
        var secondNames = second.Tools.Select(t => t.Name).ToList();
        Check(embeddings.Calls == 2 && embeddings.Inputs.Count == 12, $"2: tool descriptions were re-embedded ({embeddings.Inputs.Count} total inputs)");
        Check(secondNames.Skip(1).Take(2).All(n => n.StartsWith("web__", StringComparison.Ordinal)), $"2: web query picked [{string.Join(", ", secondNames)}]");

        // 3. Embedding failure falls back to keywords
        var failing = new FakeEmbeddingClient(Embed) { Failure = new InferenceException("embeddings down") };
        var fallback = await Selector(failing, o => o.MaxToolsPerRequest = 3).SelectAsync(tools, "create a github issue for this bug", ct);
        Check(fallback.Method == "lexical-fallback", $"3: method was '{fallback.Method}'");
        Check(fallback.Tools.FirstOrDefault()?.Name == "github__create_issue", $"3: first tool was '{fallback.Tools.FirstOrDefault()?.Name}'");

        // 4. Not configured: keywords only, no embedding calls
        var unconfigured = new FakeEmbeddingClient(Embed, configured: false);
        var lexical = await Selector(unconfigured, o => o.MaxToolsPerRequest = 3).SelectAsync(tools, "read the file notes.txt", ct);
        Check(lexical.Method == "lexical" && unconfigured.Calls == 0, $"4: method '{lexical.Method}', embedding calls {unconfigured.Calls}");
        Check(lexical.Tools.FirstOrDefault()?.Name == "fs__read_file", $"4: first tool was '{lexical.Tools.FirstOrDefault()?.Name}'");

        // 5. Catalog within the limit: everything, no embedding call
        var small = new FakeEmbeddingClient(Embed);
        var all = await Selector(small, o => o.MaxToolsPerRequest = 16).SelectAsync(tools, "anything", ct);
        Check(all.Method == "all" && all.Tools.Count == tools.Length && small.Calls == 0, $"5: method '{all.Method}', count {all.Tools.Count}, calls {small.Calls}");

        // 6. Empty query: only always-included tools
        var empty = await Selector(new FakeEmbeddingClient(Embed), o => { o.MaxToolsPerRequest = 3; o.AlwaysIncludeTools = ["math__calculate"]; })
            .SelectAsync(tools, "   ", ct);
        Check(empty.Method == "none" && empty.Tools.Select(t => t.Name).SequenceEqual(["math__calculate"]), $"6: method '{empty.Method}', tools [{string.Join(", ", empty.Tools.Select(t => t.Name))}]");

        // 7. No keyword overlap: nothing beyond always-include
        var none = await Selector(new FakeEmbeddingClient(Embed, configured: false), o => { o.MaxToolsPerRequest = 3; o.AlwaysIncludeTools = ["math__calculate"]; })
            .SelectAsync(tools, "zzz qqq", ct);
        Check(none.Tools.Select(t => t.Name).SequenceEqual(["math__calculate"]), $"7: tools [{string.Join(", ", none.Tools.Select(t => t.Name))}]");

        // 8. Helpers
        var normalized = VectorMath.Normalize([3f, 4f]);
        Check(Math.Abs(normalized[0] - 0.6f) < 1e-6 && Math.Abs(normalized[1] - 0.8f) < 1e-6, "8: Normalize([3,4]) != [0.6,0.8]");
        Check(Math.Abs(VectorMath.Dot(normalized, normalized) - 1.0) < 1e-6, "8: dot of a unit vector with itself != 1");
        Check(VectorMath.Normalize([0f, 0f]).All(v => v == 0f), "8: zero vector changed by Normalize");
        try
        {
            VectorMath.Dot([1f], [1f, 0f]);
            errors.Add("8: Dot accepted mismatched dimensions");
        }
        catch (InvalidOperationException)
        {
            // expected
        }

        var tokens = ToolSelector.Tokenize("What is the current weather in New-York?");
        Check(tokens.SetEquals(["weather", "new", "york"]), $"8: tokens were [{string.Join(", ", tokens)}]");

        // 9. Ollama embedding response parsing: integers and nulls are numbers; anything else is an InferenceException
        var (integers, integersError) = await EmbedWithResponseAsync("""{"embeddings":[[3,4]]}""", ct);
        Check(integersError is null && integers is [[var x, var y]] && Math.Abs(x - 0.6f) < 1e-6 && Math.Abs(y - 0.8f) < 1e-6,
            $"9: integer embedding not parsed and normalized ({integersError?.Message})");
        var (withNull, withNullError) = await EmbedWithResponseAsync("""{"embeddings":[[null,2]]}""", ct);
        Check(withNullError is null && withNull is [[0f, 1f]], $"9: null element not treated as 0 ({withNullError?.Message})");
        foreach (var bad in new[] { """{"embeddings":[["a",1]]}""", """{"embeddings":[[{"v":1},1]]}""", """{"embeddings":[[[1],1]]}""" })
        {
            try
            {
                var (_, badError) = await EmbedWithResponseAsync(bad, ct);
                Check(badError?.Message.Contains("non-numeric element at index 0", StringComparison.Ordinal) == true,
                    $"9: {bad} did not raise the non-numeric InferenceException ({badError?.Message ?? "no error"})");
            }
            catch (Exception ex)
            {
                errors.Add($"9: {bad} threw {ex.GetType().Name} instead of InferenceException");
            }
        }

        // 10. A batch with a vector of the wrong size caches nothing, so embeddings work again once the service recovers
        var faulty = true;
        var flaky = new FakeEmbeddingClient(text => faulty && text.StartsWith("web search", StringComparison.Ordinal) ? new[] { 1f, 0f } : Embed(text));
        var flakySelector = Selector(flaky, o => o.MaxToolsPerRequest = 3);
        var duringFault = await flakySelector.SelectAsync(tools, "search the web for news", ct);
        faulty = false;
        var afterFault = await flakySelector.SelectAsync(tools, "search the web for news", ct);
        Check(duringFault.Method == "lexical-fallback" && afterFault.Method == "embedding",
            $"10: selection was '{duringFault.Method}' with a wrong-size vector, then '{afterFault.Method}' after recovery (expected lexical-fallback, then embedding)");

        // 11. Cached vectors of an old size (the model behind the id changed) are dropped and embedded again
        var dimensions = Axes.Length;
        var resized = new FakeEmbeddingClient(text => dimensions == Axes.Length ? Embed(text) : Embed(text).Append(0.5f).ToArray());
        var resizedSelector = Selector(resized, o => o.MaxToolsPerRequest = 3);
        var beforeChange = await resizedSelector.SelectAsync(tools, "what time is it in Tokyo", ct);
        dimensions = Axes.Length + 1;
        var atChange = await resizedSelector.SelectAsync(tools, "what time is it in Tokyo", ct);
        var afterChange = await resizedSelector.SelectAsync(tools, "what time is it in Tokyo", ct);
        Check(beforeChange.Method == "embedding" && atChange.Method == "lexical-fallback" && afterChange.Method == "embedding" &&
              afterChange.Tools.FirstOrDefault()?.Name == "time__get_current_time",
            $"11: selection was '{beforeChange.Method}', '{atChange.Method}' when the size changed, then '{afterChange.Method}' " +
            $"(first tool '{afterChange.Tools.FirstOrDefault()?.Name}'); expected embedding, lexical-fallback, embedding");

        // 12. A zero or non-finite query vector is not ranked (every tool would score alike and the first name would win):
        //     keywords choose instead
        const string timeQuery = "what time is it in Tokyo";
        foreach (var (label, bad) in new (string, float[])[]
                 {
                     ("zero", new float[Axes.Length]),
                     ("NaN", Enumerable.Repeat(float.NaN, Axes.Length).ToArray())
                 })
        {
            var unusable = new FakeEmbeddingClient(text => text == timeQuery ? bad : Embed(text));
            var picked = await Selector(unusable, o => o.MaxToolsPerRequest = 1).SelectAsync(tools, timeQuery, ct);
            Check(picked.Method == "lexical-fallback" && picked.Tools.Select(t => t.Name).SequenceEqual(["time__get_current_time"]),
                $"12 ({label} query vector): selection '{picked.Method}' picked [{string.Join(", ", picked.Tools.Select(t => t.Name))}]");
        }

        // A zero tool vector is not cached either, so embeddings rank again once the service recovers
        var zeroed = true;
        var zeroing = new FakeEmbeddingClient(text => zeroed && text.StartsWith("time get current time", StringComparison.Ordinal) ? new float[Axes.Length] : Embed(text));
        var zeroingSelector = Selector(zeroing, o => o.MaxToolsPerRequest = 1);
        var withZero = await zeroingSelector.SelectAsync(tools, timeQuery, ct);
        zeroed = false;
        var recovered = await zeroingSelector.SelectAsync(tools, timeQuery, ct);
        Check(withZero.Method == "lexical-fallback" && recovered.Method == "embedding" &&
              recovered.Tools.Select(t => t.Name).SequenceEqual(["time__get_current_time"]),
            $"12: with a zero tool vector selection was '{withZero.Method}', then '{recovered.Method}' picking [{string.Join(", ", recovered.Tools.Select(t => t.Name))}]");

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Tool selection ranks, caches, and falls back correctly" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    private static float[] Embed(string text)
    {
        var lower = text.ToLowerInvariant();
        return Axes.Select(axis => lower.Contains(axis, StringComparison.Ordinal) ? 1f : 0.01f).ToArray();
    }

    private static ToolSelector Selector(IEmbeddingClient embeddings, Action<AgentOptions> configure)
    {
        var config = new ToolAgentConfig { Agent = new AgentOptions { EmbeddingModel = "fake-embed" } };
        configure(config.Agent);
        return new ToolSelector(embeddings, Options.Create(config), NullLogger<ToolSelector>.Instance);
    }

    private static ToolDescriptor Tool(string name, string description)
    {
        using var schema = JsonDocument.Parse("""{"type":"object","properties":{}}""");
        return new ToolDescriptor(name, name.Split("__")[0], name.Split("__")[1], description, schema.RootElement.Clone());
    }

    private static async Task<(float[][]? Vectors, InferenceException? Error)> EmbedWithResponseAsync(string json, CancellationToken ct)
    {
        var client = new OllamaEmbeddingClient(
            new StubHttpClientFactory(_ => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
            }),
            Options.Create(new ToolAgentConfig { Agent = new AgentOptions() }));
        try
        {
            return (await client.EmbedAsync(["one"], ct), null);
        }
        catch (InferenceException ex)
        {
            return (null, ex);
        }
    }
}
