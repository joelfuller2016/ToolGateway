using Microsoft.Extensions.Options;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// <see cref="IOptionsMonitor{TOptions}"/> whose value can never be read, simulating a rejected configuration
/// reload: a validation failure by default, or the given failure (for example a binding error).
/// </summary>
internal sealed class ThrowingOptionsMonitor<T> : IOptionsMonitor<T> where T : class
{
    private readonly Func<Exception> _failure;

    public ThrowingOptionsMonitor(Func<Exception>? failure = null) =>
        _failure = failure ?? (() => new OptionsValidationException(string.Empty, typeof(T), ["Auth: simulated invalid reload"]));

    public T CurrentValue => throw _failure();

    public T Get(string? name) => CurrentValue;

    public IDisposable? OnChange(Action<T, string?> listener) => null;
}
