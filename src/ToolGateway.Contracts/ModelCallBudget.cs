namespace ToolGateway.Contracts;

/// <summary>A request-local completion budget and deadline, shared by nested workflows.</summary>
public sealed class ModelCallBudget : IDisposable
{
    private readonly CancellationTokenSource _deadline;
    private int _calls;

    /// <summary>Creates a budget with a hard ceiling of 32 completions and 30 minutes.</summary>
    public ModelCallBudget(int maxCalls, int timeoutSeconds, CancellationToken cancellationToken)
    {
        if (maxCalls is < 1 or > 32 || timeoutSeconds is < 1 or > 1800)
            throw new InvalidOperationException("Model-call budget must be 1-32 calls and 1-1800 seconds.");
        MaxCalls = maxCalls;
        _deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
    }

    /// <summary>Maximum chat-completion calls, including a final answer.</summary>
    public int MaxCalls { get; }
    /// <summary>Calls still available to this request.</summary>
    public int RemainingCalls => Math.Max(0, MaxCalls - Volatile.Read(ref _calls));
    /// <summary>Cancellation from either the client or the total request deadline.</summary>
    public CancellationToken Token => _deadline.Token;

    /// <summary>Reserves a call before any inference is sent.</summary>
    public void ConsumeCall()
    {
        Token.ThrowIfCancellationRequested();
        if (Interlocked.Increment(ref _calls) > MaxCalls)
            throw new ModelCallBudgetExceededException();
    }

    /// <inheritdoc />
    public void Dispose() => _deadline.Dispose();
}

/// <summary>The workflow tried to exceed its configured number of completions.</summary>
public sealed class ModelCallBudgetExceededException : InvalidOperationException
{
    /// <summary>Creates an exception with a credential-free public message.</summary>
    public ModelCallBudgetExceededException() : base("Model-call budget exhausted.") { }
}
