using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Host.Services;

/// <summary>
/// Runs plugin tests and streams results via <see cref="IAsyncEnumerable{T}"/>.
/// Each test executes in isolation -- one failure does not stop the rest.
/// </summary>
public sealed class TestRunnerService : ITestRunnerService
{
    private readonly TestDiscoveryService _discovery;
    private readonly ILogger<TestRunnerService> _logger;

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
        var target = tests.FirstOrDefault(t => GetTestName(t) == testName);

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
    /// Uses the actual interface type for method resolution to support explicit implementations.
    /// </summary>
    private async Task<TestResult> ExecuteTestSafe(string pluginName, object testInstance, CancellationToken ct)
    {
        var testName = GetTestName(testInstance);
        var category = GetTestCategory(testInstance);
        var sw = Stopwatch.StartNew();

        try
        {
            _logger.LogDebug("Running test {PluginName}/{TestName}", pluginName, testName);

            // Resolve RunAsync through the interface type (handles explicit implementations)
            var interfaceType = testInstance.GetType()
                .GetInterfaces()
                .FirstOrDefault(i => i.IsGenericType &&
                                     i.GetGenericTypeDefinition() == typeof(IPluginTest<>));

            var runMethod = interfaceType?.GetMethod(nameof(IPluginTest<object>.RunAsync))
                            ?? testInstance.GetType().GetMethod(nameof(IPluginTest<object>.RunAsync));

            if (runMethod is null)
            {
                sw.Stop();
                return new TestResult(
                    Passed: false,
                    TestName: testName,
                    PluginName: pluginName,
                    Category: category,
                    Message: "Test type does not expose a RunAsync method.",
                    Duration: sw.Elapsed,
                    ErrorDetail: null);
            }

            var task = (Task<TestResult>)runMethod.Invoke(testInstance, [ct])!;
            var result = await task;
            sw.Stop();

            _logger.LogDebug("Test {PluginName}/{TestName} completed: {Passed} in {Duration}ms",
                pluginName, testName, result.Passed, sw.ElapsedMilliseconds);

            return result;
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

    private static string GetTestName(object testInstance)
    {
        var prop = testInstance.GetType().GetProperty(nameof(IPluginTest<object>.TestName));
        return prop?.GetValue(testInstance) as string ?? "Unknown";
    }

    private static TestCategory GetTestCategory(object testInstance)
    {
        var prop = testInstance.GetType().GetProperty(nameof(IPluginTest<object>.Category));
        return prop?.GetValue(testInstance) is TestCategory cat ? cat : TestCategory.Unit;
    }
}
