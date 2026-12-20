using Microsoft.Extensions.Options;

namespace ToolGateway.Host.Tests.Security;

/// <summary>Fixed-value <see cref="IOptionsMonitor{TOptions}"/> for exercising handlers in-process.</summary>
internal sealed class StaticOptionsMonitor<T> : IOptionsMonitor<T>
{
    public StaticOptionsMonitor(T value) => CurrentValue = value;

    public T CurrentValue { get; }

    public T Get(string? name) => CurrentValue;

    public IDisposable? OnChange(Action<T, string?> listener) => null;
}
