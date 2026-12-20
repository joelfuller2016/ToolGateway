using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.AiCounsel.Tests;

/// <summary>
/// When a deliberation is cancelled or times out, its process tree is ended, and a failure to end it (the exceptions
/// <see cref="Process.Kill(bool)"/> documents) is logged without replacing the cancellation or the timeout.
/// </summary>
public sealed class ProcessCleanupTest : IPluginTest<AiCounselPlugin>
{
    public string TestName => "process-cleanup";
    public string PluginName => "ai-counsel";
    public string Description => "A failed process-tree kill is logged and never replaces the cancellation or timeout being reported";
    public TestCategory Category => TestCategory.Unit;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        var failures = new (string Name, Func<Exception> Create)[]
        {
            ("access denied", () => new Win32Exception(5)),
            ("a descendant could not be ended", () => new AggregateException(new Win32Exception(5))),
            ("process already exited", () => new InvalidOperationException("No process is associated with this object.")),
            ("remote process", () => new NotSupportedException("The process is on a remote computer.")),
            ("ended cleanly", () => null!)
        };

        foreach (var (name, create) in failures)
        {
            foreach (var callerCancelled in new[] { true, false })
            {
                // The wait ends cancelled: by the caller, or by the deadline while the caller still waits.
                using var caller = new CancellationTokenSource();
                using var deadline = new CancellationTokenSource();
                if (callerCancelled) caller.Cancel();
                deadline.Cancel();
                var waited = Task.FromCanceled((callerCancelled ? caller : deadline).Token);

                var kills = 0;
                var logger = new WarningLogger();
                Exception? reported = null;
                try
                {
                    await AiCounselService.AwaitOwnedProcessAsync(waited, () =>
                    {
                        kills++;
                        if (create() is { } failure) throw failure;
                    }, 7, logger, caller.Token);
                }
                catch (Exception ex)
                {
                    reported = ex;
                }

                var expected = callerCancelled ? "cancellation" : "timeout";
                var ok = callerCancelled ? reported is OperationCanceledException : reported is TimeoutException;
                if (!ok || kills != 1)
                {
                    errors.Add($"{name}, {expected}: reported {reported?.GetType().Name ?? "nothing"} ('{reported?.Message}') after {kills} kill attempt(s)");
                }
                else if (name != "ended cleanly" && logger.Warnings == 0)
                {
                    errors.Add($"{name}, {expected}: the failed kill was not logged");
                }
            }
        }

        // A deliberation that finishes is not killed.
        var finishedKills = 0;
        await AiCounselService.AwaitOwnedProcessAsync(Task.CompletedTask, () => finishedKills++, 7, new WarningLogger(), ct);
        if (finishedKills != 0)
            errors.Add($"A finished process was killed {finishedKills} time(s)");

        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Cleanup failures are logged; the cancellation or timeout is still reported" : string.Join("; ", errors),
            sw.Elapsed, null);
    }

    private sealed class WarningLogger : ILogger
    {
        public int Warnings { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Warnings++;
        }
    }
}
