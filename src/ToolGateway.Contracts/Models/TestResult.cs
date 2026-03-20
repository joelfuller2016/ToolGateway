using System.Text.Json.Serialization;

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
/// <param name="ErrorDetail">Optional error detail string when the test fails (serialization-safe).</param>
public sealed record TestResult(
    bool Passed,
    string TestName,
    string PluginName,
    TestCategory Category,
    string? Message,
    TimeSpan Duration,
    string? ErrorDetail)
{
    /// <summary>
    /// The captured exception, if any. Excluded from JSON serialization
    /// because Exception.TargetSite (MethodBase) is not serializable.
    /// </summary>
    [JsonIgnore]
    public Exception? Exception { get; init; }
}
