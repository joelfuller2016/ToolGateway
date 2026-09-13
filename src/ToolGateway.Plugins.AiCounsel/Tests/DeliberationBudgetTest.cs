using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.AiCounsel.Tests;

public sealed class DeliberationBudgetTest : IPluginTest<AiCounselPlugin>
{
    public string TestName => "deliberation-budget";
    public string PluginName => "ai-counsel";
    public string Description => "Rejects excessive rounds and implicit participant defaults before starting Python";
    public TestCategory Category => TestCategory.Unit;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        using var service = new AiCounselService(NullLogger<AiCounselService>.Instance,
            Options.Create(new AiCounselConfig { Enabled = true, PythonPath = "must-never-start", LocalPath = "must-never-start" }));
        foreach (var rounds in new[] { 0, 4, int.MaxValue })
        {
            try { await service.DeliberateAsync("question", rounds: rounds, participants: [("openai", "model")], ct: ct); errors.Add("Invalid round budget accepted"); }
            catch (InvalidOperationException) { }
        }
        try { await service.DeliberateAsync("question", ct: ct); errors.Add("Implicit participant defaults accepted"); }
        catch (InvalidOperationException) { }
        try { await service.DeliberateAsync("question", participants: Enumerable.Repeat(("openai", "model"), 5).ToArray(), ct: ct); errors.Add("Participant limit ignored"); }
        catch (InvalidOperationException) { }
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Invalid deliberation budgets fail before process launch" : string.Join("; ", errors), sw.Elapsed, null);
    }
}
