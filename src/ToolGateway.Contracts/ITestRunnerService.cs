using ToolGateway.Contracts.Models;

namespace ToolGateway.Contracts;

/// <summary>
/// Executes plugin tests and streams results asynchronously.
/// Supports running all tests, tests for a single plugin, or an individual test by name.
/// </summary>
public interface ITestRunnerService
{
    /// <summary>
    /// Runs every discovered test across all registered plugins and streams results as they complete.
    /// </summary>
    /// <param name="ct">Cancellation token to abort the test run.</param>
    /// <returns>An asynchronous stream of <see cref="TestResult"/> instances.</returns>
    IAsyncEnumerable<TestResult> RunAllTestsAsync(CancellationToken ct);

    /// <summary>
    /// Runs all tests belonging to a specific plugin and streams results as they complete.
    /// </summary>
    /// <param name="pluginName">The unique name of the plugin whose tests should be run.</param>
    /// <param name="ct">Cancellation token to abort the test run.</param>
    /// <returns>An asynchronous stream of <see cref="TestResult"/> instances for the specified plugin.</returns>
    IAsyncEnumerable<TestResult> RunPluginTestsAsync(string pluginName, CancellationToken ct);

    /// <summary>
    /// Runs a single test identified by plugin name and test name.
    /// </summary>
    /// <param name="pluginName">The unique name of the plugin owning the test.</param>
    /// <param name="testName">The unique name of the test to run.</param>
    /// <param name="ct">Cancellation token to abort the test.</param>
    /// <returns>The <see cref="TestResult"/> from the single test execution.</returns>
    Task<TestResult> RunTestAsync(string pluginName, string testName, CancellationToken ct);
}
