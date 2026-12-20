using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

public sealed class WorkflowBudgetTest : IPluginTest<SelfImproverPlugin>
{
    public string TestName => "workflow-budget";
    public string PluginName => "self-improver";
    public string Description => "Bounds refinement calls, isolates concurrent budgets and cancels slow inference";
    public TestCategory Category => TestCategory.Unit;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        void Check(bool value, string error) { if (!value) errors.Add(error); }
        using (var budget = new ModelCallBudget(1, 30, ct))
        {
            budget.ConsumeCall();
            try { budget.ConsumeCall(); errors.Add("Exhausted budget accepted another call"); }
            catch (ModelCallBudgetExceededException) { }
        }
        var data = DispatchProxy.Create<ISelfImproverDataService, ResearchDataFake>();
        using var handler = new BudgetInferenceFake();
        using var service = new SelfImproverService(NullLogger<SelfImproverService>.Instance,
            Options.Create(new SelfImproverConfig { Enabled = true, MaxModelCalls = 2, RequestTimeoutSeconds = 1 }), data, null, handler);
        try { await service.RefineAsync(new("task", null, null, 2), ct); errors.Add("Unaffordable refinement accepted"); }
        catch (InvalidOperationException) { }
        Check(handler.Calls == 0, "Invalid iteration request consumed inference");

        var results = await Task.WhenAll(
            service.RefineAsync(new("task one", null, null, null), ct),
            service.RefineAsync(new("task two", null, null, null), ct));
        Check(handler.Calls == 4 && results.All(r => r.Iterations == 1), "Concurrent requests shared a counter or exceeded their call cap");

        handler.Delay = TimeSpan.FromSeconds(10);
        var timer = Stopwatch.StartNew();
        try { await service.RefineAsync(new("slow task", null, null, null), ct); errors.Add("Deadline did not cancel inference"); }
        catch (OperationCanceledException) { }
        Check(timer.Elapsed < TimeSpan.FromSeconds(5), "Deadline did not bound inference latency");
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        var before = handler.Calls;
        try { await service.RefineAsync(new("cancelled task", null, null, null), cancelled.Token); errors.Add("Caller cancellation swallowed"); }
        catch (OperationCanceledException) { }
        Check(handler.Calls == before, "Cancelled request sent inference");
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Call budgets, concurrent requests and deadlines are bounded" : string.Join("; ", errors), sw.Elapsed, null);
    }
}

internal sealed class BudgetInferenceFake : HttpMessageHandler
{
    private int _calls;
    public int Calls => Volatile.Read(ref _calls);
    public TimeSpan Delay { get; set; } = TimeSpan.FromMilliseconds(20);
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Interlocked.Increment(ref _calls);
        await Task.Delay(Delay, ct);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new
        { choices = new[] { new { message = new { content = "{\"score\":10,\"critique\":\"Improve accuracy\"}" } } } }), Encoding.UTF8, "application/json") };
    }
}
