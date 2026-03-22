using ToolGateway.Contracts.Models;

namespace ToolGateway.Contracts;

/// <summary>
/// Non-generic base interface for plugin tests, providing compile-time access
/// to common test properties without requiring knowledge of the plugin type.
/// </summary>
public interface IPluginTestBase
{
    /// <summary>
    /// Gets the unique name of this test within its plugin.
    /// </summary>
    string TestName { get; }

    /// <summary>
    /// Gets a human-readable description of what this test verifies.
    /// </summary>
    string Description { get; }

    /// <summary>
    /// Gets the category classifying the scope of this test.
    /// </summary>
    TestCategory Category { get; }

    /// <summary>
    /// Gets the name of the plugin this test belongs to.
    /// </summary>
    string PluginName { get; }

    /// <summary>
    /// Executes the test and returns the result.
    /// </summary>
    /// <param name="ct">Cancellation token to abort the test.</param>
    /// <returns>A <see cref="TestResult"/> describing the outcome.</returns>
    Task<TestResult> RunAsync(CancellationToken ct);
}

/// <summary>
/// Defines a single executable test scoped to a specific plugin type.
/// Tests are discovered and run by the gateway's test infrastructure.
/// </summary>
/// <typeparam name="TPlugin">The plugin type this test targets. Must be a reference type.</typeparam>
public interface IPluginTest<TPlugin> : IPluginTestBase where TPlugin : class
{
}
