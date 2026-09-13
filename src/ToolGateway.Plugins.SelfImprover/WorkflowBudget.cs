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
