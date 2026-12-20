using System.Net.Http.Json;
using ToolGateway.Contracts;

namespace ToolGateway.Plugins.SelfImprover;

public sealed partial class SelfImproverService
{
    private readonly AsyncLocal<ModelCallBudget?> _activeBudget = new();

    // Synchronous entry is intentional: nested async calls inherit the budget in their
    // execution context, while concurrent top-level requests receive independent budgets.
    private WorkflowBudget BeginBudget(CancellationToken ct)
    {
        if (!_config.Enabled) throw new InvalidOperationException("SelfImprover is disabled; enable it explicitly after evaluation.");
        var previous = _activeBudget.Value;
        var current = previous ?? new ModelCallBudget(_config.MaxModelCalls, _config.RequestTimeoutSeconds, ct);
        _activeBudget.Value = current;
        return new WorkflowBudget(this, current, previous);
    }

    // A workflow stops for its call budget, or for a cancellation of its own token (the deadline or the caller). Any
    // other exception, a cancellation from HttpClient's per-call timeout included, is a failure of the step that raised it.
    private static bool StopsWorkflow(Exception ex, CancellationToken workflow) =>
        ex is ModelCallBudgetExceededException || (ex is OperationCanceledException && workflow.IsCancellationRequested);

    // Posts a chat completion. HttpClient's per-call timeout cancels the request without cancelling the workflow token:
    // that is an upstream failure, reported like an unreachable ZeroRouter rather than as the workflow deadline or the
    // caller's cancellation, which propagate.
    private async Task<HttpResponseMessage> SendCompletionAsync(object payload, HttpCompletionOption completion, CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions") { Content = JsonContent.Create(payload, options: JsonOpts) };
        try
        {
            return await _httpClient.SendAsync(request, completion, ct);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new HttpRequestException($"ZeroRouter did not answer within the {_httpClient.Timeout.TotalSeconds:0}-second timeout.", ex);
        }
    }

    private sealed class WorkflowBudget(SelfImproverService owner, ModelCallBudget current, ModelCallBudget? previous) : IDisposable
    {
        public CancellationToken Token => current.Token;
        public int RemainingCalls => current.RemainingCalls;

        public void Dispose()
        {
            owner._activeBudget.Value = previous;
            if (previous is null) current.Dispose();
        }
    }
}
