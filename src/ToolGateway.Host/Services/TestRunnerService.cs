using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Host.Services;

/// <summary>
/// Runs plugin tests and streams results via <see cref="IAsyncEnumerable{T}"/>.
/// Each test executes in isolation -- one failure does not stop the rest.
/// Tests that exceed <see cref="DefaultTestTimeout"/> are cancelled automatically.
/// </summary>
public sealed class TestRunnerService : ITestRunnerService
{
    private readonly TestDiscoveryService _discovery;
    private readonly ILogger<TestRunnerService> _logger;

    /// <summary>
    /// Maximum time a single test may run before being cancelled.
    /// Prevents one hanging test from blocking the entire suite.
    /// Integration and E2E tests get longer timeouts since they involve external services.
    /// </summary>
    private static readonly TimeSpan DefaultTestTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan IntegrationTestTimeout = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan EndToEndTestTimeout = TimeSpan.FromSeconds(180);

    public TestRunnerService(TestDiscoveryService discovery, ILogger<TestRunnerService> logger)
    {
        _discovery = discovery;
        _logger = logger;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<TestResult> RunAllTestsAsync(
        [EnumeratorCancellation] CancellationToken ct)
    {
        var allTests = _discovery.GetAllTestInstances();
        _logger.LogInformation("Running all {Count} discovered test(s)", allTests.Count);

        foreach (var (pluginName, testInstance) in allTests)
        {
            ct.ThrowIfCancellationRequested();

            var result = await ExecuteTestSafe(pluginName, testInstance, ct);
            yield return result;
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<TestResult> RunPluginTestsAsync(
        string pluginName,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var tests = _discovery.GetTestInstancesForPlugin(pluginName);

        if (tests.Count == 0)
        {
            _logger.LogWarning("No tests found for plugin: {PluginName}", pluginName);
            yield break;
        }

        _logger.LogInformation("Running {Count} test(s) for plugin {PluginName}", tests.Count, pluginName);

        foreach (var testInstance in tests)
        {
            ct.ThrowIfCancellationRequested();

            var result = await ExecuteTestSafe(pluginName, testInstance, ct);
            yield return result;
        }
    }

    /// <inheritdoc />
    public async Task<TestResult> RunTestAsync(string pluginName, string testName, CancellationToken ct)
    {
        var tests = _discovery.GetTestInstancesForPlugin(pluginName);
        var target = tests.FirstOrDefault(t => t.TestName == testName);

        if (target is null)
        {
            _logger.LogWarning("Test {TestName} not found for plugin {PluginName}", testName, pluginName);
            return new TestResult(
                Passed: false,
                TestName: testName,
                PluginName: pluginName,
                Category: TestCategory.Unit,
                Message: $"Test '{testName}' was not found for plugin '{pluginName}'.",
                Duration: TimeSpan.Zero,
                ErrorDetail: null);
        }

        return await ExecuteTestSafe(pluginName, target, ct);
    }

    /// <summary>
    /// Executes a single test instance with full error isolation and timing.
    /// Uses the <see cref="IPluginTestBase"/> interface directly -- no reflection needed.
    /// </summary>
    private async Task<TestResult> ExecuteTestSafe(string pluginName, IPluginTestBase testInstance, CancellationToken ct)
    {
        var testName = testInstance.TestName;
        var category = testInstance.Category;
        var sw = Stopwatch.StartNew();

        // Pick timeout based on test category — integration/E2E tests get more time.
        var timeout = category switch
        {
            TestCategory.Integration => IntegrationTestTimeout,
            TestCategory.EndToEnd => EndToEndTestTimeout,
            _ => DefaultTestTimeout
        };

        // Create a linked token that cancels on EITHER caller cancellation OR per-test timeout.
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        try
        {
            _logger.LogDebug("Running test {PluginName}/{TestName} (timeout: {Timeout}s, category: {Category})",
                pluginName, testName, timeout.TotalSeconds, category);

            var result = await testInstance.RunAsync(timeoutCts.Token);
            sw.Stop();

            _logger.LogDebug("Test {PluginName}/{TestName} completed: {Passed} in {Duration}ms",
                pluginName, testName, result.Passed, sw.ElapsedMilliseconds);

            return result;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeoutCts.IsCancellationRequested)
        {
            // Per-test timeout — not a caller cancellation.
            sw.Stop();
            _logger.LogWarning("Test {PluginName}/{TestName} timed out after {Timeout}s",
                pluginName, testName, timeout.TotalSeconds);
            return new TestResult(
                Passed: false,
                TestName: testName,
                PluginName: pluginName,
                Category: category,
                Message: $"Test timed out after {timeout.TotalSeconds}s.",
                Duration: sw.Elapsed,
                ErrorDetail: $"Exceeded {timeout.TotalSeconds}s timeout ({category} category). The test may depend on an unavailable service.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            sw.Stop();
            _logger.LogWarning("Test {PluginName}/{TestName} was cancelled", pluginName, testName);
            return new TestResult(
                Passed: false,
                TestName: testName,
                PluginName: pluginName,
                Category: category,
                Message: "Test execution was cancelled.",
                Duration: sw.Elapsed,
                ErrorDetail: null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            _logger.LogError(ex, "Test {PluginName}/{TestName} threw an exception", pluginName, testName);
            return new TestResult(
                Passed: false,
                TestName: testName,
                PluginName: pluginName,
                Category: category,
                Message: $"Unhandled exception: {ex.Message}",
                Duration: sw.Elapsed,
                ErrorDetail: ex.Message) { Exception = ex };
        }
    }
}
