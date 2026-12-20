using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.SelfImprover.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

/// <summary>
/// Prompt evolution asks the model for only as many variants as its model-call budget can score against the current
/// prompt, so a run that starts saves its result; a run that cannot score one variant is refused before inference.
/// </summary>
public sealed class PromptEvolutionBudgetTest : IPluginTest<SelfImproverPlugin>
{
    public string TestName => "evolve-prompt-budget";
    public string PluginName => "self-improver";
    public string Description => "Prompt evolution fits its variants into the model-call budget and refuses one that cannot fit before inference";
    public TestCategory Category => TestCategory.Unit;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        void Check(bool value, string error) { if (!value) errors.Add(error); }

        // The model always offers three variants, whatever number it is asked for.
        static Task<string> Answer(string system, CancellationToken _) => Task.FromResult(
            system.Contains("Generate exactly", StringComparison.Ordinal)
                ? """{"variants":[{"prompt":"variant one","rationale":"a"},{"prompt":"variant two","rationale":"b"},{"prompt":"variant three","rationale":"c"}]}"""
                : system.StartsWith("Score this output", StringComparison.Ordinal) ? """{"score":70}""" : "candidate output");

        async Task<(EvolvePromptResponse? Result, Exception? Error, WorkflowInferenceFake Inference, WorkflowDataFake Data)> Evolve(
            SelfImproverConfig config, int testCases)
        {
            var (data, state) = WorkflowDataFake.Create();
            var inference = new WorkflowInferenceFake { Answer = Answer };
            using var service = new SelfImproverService(NullLogger<SelfImproverService>.Instance, Options.Create(config), data, null, inference);
            var request = new EvolvePromptRequest("app", "task", "current prompt",
                Enumerable.Range(1, testCases).Select(i => new TestCase($"input {i}", $"expected {i}")).ToList(), null);
            try
            {
                return (await service.EvolvePromptAsync(request, ct), null, inference, state);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                return (null, ex, inference, state);
            }
        }

        // The default budget (8 calls) with one test case: one call writes the variants, then each candidate, the current
        // prompt included, takes two calls (an output and its score). That pays for two variants: 1 + 3 x 2 = 7 calls.
        var (fitted, fittedError, fittedInference, fittedData) = await Evolve(new SelfImproverConfig { Enabled = true }, 1);
        Check(fittedError is null, $"Default budget, one test case: {fittedError?.GetType().Name} '{fittedError?.Message}' after {fittedInference.Calls} call(s)");
        if (fitted is not null)
        {
            Check(fitted.Candidates.Count == 3 && fitted.Candidates.Count(c => c.PromptText == "current prompt") == 1,
                $"Default budget: expected the current prompt and two variants, got [{string.Join(", ", fitted.Candidates.Select(c => c.PromptText))}]");
            Check(fittedInference.Calls == 7, $"Default budget: expected 7 completions, got {fittedInference.Calls}");
            Check(fittedInference.SystemPrompts.First().Contains("Generate exactly 2 variants", StringComparison.Ordinal),
                $"Default budget: the variant request was '{fittedInference.SystemPrompts.First()}'");
            Check(fittedData.Operations.Contains(nameof(ISelfImproverDataService.SavePromptVersionAsync)),
                "Default budget: the best prompt was not saved");
        }

        // Two test cases on the default budget cannot score even one variant (1 + 2 x 4 = 9 calls): refused before inference.
        var (_, refusedError, refusedInference, refusedData) = await Evolve(new SelfImproverConfig { Enabled = true }, 2);
        Check(refusedError is InvalidOperationException and not ModelCallBudgetExceededException && refusedInference.Calls == 0,
            $"Default budget, two test cases: expected a refusal before inference, got {refusedError?.GetType().Name ?? "success"} " +
            $"'{refusedError?.Message}' after {refusedInference.Calls} call(s)");
        Check(!refusedData.Operations.Contains(nameof(ISelfImproverDataService.SavePromptVersionAsync)),
            "Default budget, two test cases: a prompt version was saved");

        // A budget with room keeps the full search: three variants and the current prompt, 1 + 4 x 2 = 9 calls.
        var (full, fullError, fullInference, _) = await Evolve(new SelfImproverConfig { Enabled = true, MaxModelCalls = 32 }, 1);
        Check(fullError is null && full?.Candidates.Count == 4 && fullInference.Calls == 9,
            $"Budget of 32: expected 4 candidates in 9 completions, got {full?.Candidates.Count} in {fullInference.Calls} " +
            $"({fullError?.GetType().Name} '{fullError?.Message}')");

        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Prompt evolution scores only the variants its budget allows and refuses unaffordable runs up front" : string.Join("; ", errors),
            sw.Elapsed, null);
    }
}
