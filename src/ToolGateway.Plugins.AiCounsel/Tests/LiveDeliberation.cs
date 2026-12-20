using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.AiCounsel.Tests;

/// <summary>What the live deliberation tests share: their skip while AI Counsel is disabled, and their participants.</summary>
internal static class LiveDeliberation
{
    /// <summary>
    /// A passing skip while AI Counsel is disabled, as it is by default, so a default test run does not report the
    /// intentional disablement as a failed deliberation; null when the live test should run.
    /// </summary>
    public static TestResult? SkipWhenDisabled(AiCounselConfig config, IPluginTestBase test) => config.Enabled
        ? null
        : new TestResult(true, test.TestName, test.PluginName, test.Category,
            "Skipped: AI Counsel is disabled (Plugins:AiCounsel:Enabled); enable it to run its live deliberation tests", TimeSpan.Zero, null);

    /// <summary>
    /// The service requires explicit participants: two ZeroRouter participants on the configured default model (the
    /// "2x auto" quick-consensus setup in the plugin's instructions), within the configured participant limit.
    /// </summary>
    public static IReadOnlyList<(string adapter, string model)> Participants(AiCounselConfig config) =>
        Enumerable.Repeat(("zerorouter", config.DefaultModel), Math.Min(2, Math.Clamp(config.MaxParticipants, 1, 4))).ToList();
}
