using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

/// <summary>Opt-in for the live tests that call ZeroRouter through the plugin's workflow endpoints.</summary>
internal static class LiveTestGate
{
    /// <summary>
    /// A passing skip while SelfImprover is disabled, as it is by default: its workflow endpoints then refuse work, and
    /// a default test run must not report that intentional disablement as failed workflows. Null when the test should run.
    /// </summary>
    public static TestResult? SkipWhenDisabled(SelfImproverConfig config, IPluginTestBase test) => config.Enabled
        ? null
        : new TestResult(true, test.TestName, test.PluginName, test.Category,
            "Skipped: SelfImprover is disabled (Plugins:SelfImprover:Enabled); enable it to run its live workflow tests", TimeSpan.Zero, null);
}
