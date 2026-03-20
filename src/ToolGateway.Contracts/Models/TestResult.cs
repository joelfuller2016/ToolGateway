namespace ToolGateway.Contracts.Models;

/// <summary>
/// Immutable result of a single plugin test execution.
/// </summary>
/// <param name="Passed">Indicates whether the test passed.</param>
/// <param name="TestName">Name of the test that was executed.</param>
/// <param name="PluginName">Name of the plugin the test belongs to.</param>
/// <param name="Category">Classification of the test scope.</param>
/// <param name="Message">Optional human-readable message providing additional context.</param>
/// <param name="Duration">Wall-clock time elapsed during test execution.</param>
/// <param name="Exception">Optional exception captured when the test fails unexpectedly.</param>
public sealed record TestResult(
    bool Passed,
    string TestName,
    string PluginName,
    TestCategory Category,
    string? Message,
    TimeSpan Duration,
    Exception? Exception);
