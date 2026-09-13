using Microsoft.Extensions.Options;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// <see cref="IOptionsMonitor{TOptions}"/> whose value always fails validation, simulating a rejected
/// configuration reload.
/// </summary>
internal sealed class ThrowingOptionsMonitor<T> : IOptionsMonitor<T> where T : class
{
    public T CurrentValue => throw new OptionsValidationException(string.Empty, typeof(T), ["Auth: simulated invalid reload"]);

    public T Get(string? name) => CurrentValue;

    public IDisposable? OnChange(Action<T, string?> listener) => null;
}
