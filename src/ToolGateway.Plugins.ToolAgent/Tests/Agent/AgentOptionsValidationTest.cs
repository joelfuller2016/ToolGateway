using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Agent;

namespace ToolGateway.Plugins.ToolAgent.Tests.Agent;

/// <summary>Verifies <see cref="AgentOptionsValidator"/> accepts valid settings and reports each invalid one.</summary>
public sealed class AgentOptionsValidationTest : IPluginTest<ToolAgentPlugin>
{
    public string TestName => "agent-options-validation";
    public string Description => "Validates agent URLs, models, default model, embedding settings, and numeric limits";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => ToolAgentPlugin.PluginName;

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        void Check(bool condition, string failure)
        {
            if (!condition) errors.Add(failure);
        }

        Check(AgentOptionsValidator.Validate(new AgentOptions()).Count == 0,
            $"Default options reported errors: {string.Join("; ", AgentOptionsValidator.Validate(new AgentOptions()))}");

        var valid = new AgentOptions
        {
            InferenceBaseUrl = "http://localhost:11434/v1",
            Models =
            [
                new AgentModelConfig { Id = "small", InferenceModel = "gpt-oss:20b" },
                new AgentModelConfig { Id = "large", InferenceModel = "qwen3.6:35b", MaxToolRounds = 8 }
            ],
            DefaultModelId = "small",
            EmbeddingBaseUrl = null
        };
        Check(AgentOptionsValidator.Validate(valid).Count == 0, $"Valid options reported errors: {string.Join("; ", AgentOptionsValidator.Validate(valid))}");
        Check(ToolAgentConfigValidator.Validate(new ToolAgentConfig { Agent = valid }).Count == 0, "Valid agent options failed plugin validation");

        var invalid = AgentOptionsValidator.Validate(new AgentOptions
        {
            InferenceBaseUrl = "ftp://models",
            InferenceTimeoutSeconds = 1,
            Models =
            [
                new AgentModelConfig { Id = "dup", InferenceModel = "a" },
                new AgentModelConfig { Id = "dup", InferenceModel = "" },
                new AgentModelConfig { Id = "", InferenceModel = "b", MaxToolRounds = 50 }
            ],
            DefaultModelId = "missing",
            EmbeddingBaseUrl = "not a url",
            EmbeddingModel = "",
            MaxToolsPerRequest = 0,
            MaxToolRounds = 99,
            MaxToolCallsPerRound = 0,
            MaxInvalidToolCalls = -1,
            ToolRoundTemperature = 3
        });

        foreach (var expected in new[]
                 {
                     "InferenceBaseUrl", "InferenceTimeoutSeconds", "duplicate model id", "InferenceModel is required",
                     "Id is required", "Agent.Models[2]: MaxToolRounds", "DefaultModelId 'missing'", "EmbeddingBaseUrl",
                     "EmbeddingModel is required", "MaxToolsPerRequest", "Agent.MaxToolRounds 99", "MaxToolCallsPerRound",
                     "MaxInvalidToolCalls", "ToolRoundTemperature"
                 })
        {
            Check(invalid.Any(e => e.Contains(expected, StringComparison.Ordinal)), $"Missing validation error containing '{expected}'");
        }

        var unlisted = AgentOptionsValidator.Validate(new AgentOptions { DefaultModelId = "ollama/gpt-oss:20b", AllowUnlistedModels = true });
        Check(unlisted.Count == 0, "Unlisted default model rejected although AllowUnlistedModels is true");

        // Every numeric range: both accepted endpoints and both adjacent rejections, each isolated from a valid baseline.
        var boundaries = new (string Case, Action<AgentOptions> Apply, string? ExpectedErrorPrefix)[]
        {
            ("MaxModelCalls=0", o => o.MaxModelCalls = 0, "Agent.MaxModelCalls "),
            ("MaxModelCalls=22", o => o.MaxModelCalls = 22, "Agent.MaxModelCalls "),
            ("MaxModelCalls=1", o => o.MaxModelCalls = 1, null),
            ("MaxModelCalls=21", o => o.MaxModelCalls = 21, null),
            ("RequestTimeoutSeconds=0", o => o.RequestTimeoutSeconds = 0, "Agent.RequestTimeoutSeconds "),
            ("RequestTimeoutSeconds=1801", o => o.RequestTimeoutSeconds = 1801, "Agent.RequestTimeoutSeconds "),
            ("RequestTimeoutSeconds=1", o => o.RequestTimeoutSeconds = 1, null),
            ("RequestTimeoutSeconds=1800", o => o.RequestTimeoutSeconds = 1800, null),
            ("InferenceTimeoutSeconds=5", o => o.InferenceTimeoutSeconds = 5, null),
            ("InferenceTimeoutSeconds=1800", o => o.InferenceTimeoutSeconds = 1800, null),
            ("InferenceTimeoutSeconds=4", o => o.InferenceTimeoutSeconds = 4, "Agent.InferenceTimeoutSeconds "),
            ("InferenceTimeoutSeconds=1801", o => o.InferenceTimeoutSeconds = 1801, "Agent.InferenceTimeoutSeconds "),
            ("Models[m].MaxToolRounds=1", o => o.Models[0].MaxToolRounds = 1, null),
            ("Models[m].MaxToolRounds=20", o => o.Models[0].MaxToolRounds = 20, null),
            ("Models[m].MaxToolRounds=0", o => o.Models[0].MaxToolRounds = 0, "Agent.Models['m']: MaxToolRounds"),
            ("Models[m].MaxToolRounds=21", o => o.Models[0].MaxToolRounds = 21, "Agent.Models['m']: MaxToolRounds"),
            ("MaxToolsPerRequest=1", o => o.MaxToolsPerRequest = 1, null),
            ("MaxToolsPerRequest=64", o => o.MaxToolsPerRequest = 64, null),
            ("MaxToolsPerRequest=0", o => o.MaxToolsPerRequest = 0, "Agent.MaxToolsPerRequest "),
            ("MaxToolsPerRequest=65", o => o.MaxToolsPerRequest = 65, "Agent.MaxToolsPerRequest "),
            ("MaxToolRounds=1", o => o.MaxToolRounds = 1, null),
            ("MaxToolRounds=20", o => o.MaxToolRounds = 20, null),
            ("MaxToolRounds=0", o => o.MaxToolRounds = 0, "Agent.MaxToolRounds "),
            ("MaxToolRounds=21", o => o.MaxToolRounds = 21, "Agent.MaxToolRounds "),
            ("MaxToolCallsPerRound=1", o => o.MaxToolCallsPerRound = 1, null),
            ("MaxToolCallsPerRound=32", o => o.MaxToolCallsPerRound = 32, null),
            ("MaxToolCallsPerRound=0", o => o.MaxToolCallsPerRound = 0, "Agent.MaxToolCallsPerRound "),
            ("MaxToolCallsPerRound=33", o => o.MaxToolCallsPerRound = 33, "Agent.MaxToolCallsPerRound "),
            ("MaxInvalidToolCalls=1", o => o.MaxInvalidToolCalls = 1, null),
            ("MaxInvalidToolCalls=20", o => o.MaxInvalidToolCalls = 20, null),
            ("MaxInvalidToolCalls=0", o => o.MaxInvalidToolCalls = 0, "Agent.MaxInvalidToolCalls "),
            ("MaxInvalidToolCalls=21", o => o.MaxInvalidToolCalls = 21, "Agent.MaxInvalidToolCalls "),
            ("ToolRoundTemperature=0", o => o.ToolRoundTemperature = 0, null),
            ("ToolRoundTemperature=2", o => o.ToolRoundTemperature = 2, null),
            ("ToolRoundTemperature=-0.001", o => o.ToolRoundTemperature = -0.001, "Agent.ToolRoundTemperature "),
            ("ToolRoundTemperature=2.001", o => o.ToolRoundTemperature = 2.001, "Agent.ToolRoundTemperature "),
            ("ToolRoundTemperature=NaN", o => o.ToolRoundTemperature = double.NaN, "Agent.ToolRoundTemperature "),
            ("ToolRoundTemperature=+Infinity", o => o.ToolRoundTemperature = double.PositiveInfinity, "Agent.ToolRoundTemperature "),
            ("ToolRoundTemperature=-Infinity", o => o.ToolRoundTemperature = double.NegativeInfinity, "Agent.ToolRoundTemperature "),
            ("ToolRoundTemperature=null", o => o.ToolRoundTemperature = null, null),
            ("StreamKeepAliveInterval=100ms", o => o.StreamKeepAliveInterval = TimeSpan.FromMilliseconds(100), null),
            ("StreamKeepAliveInterval=5min", o => o.StreamKeepAliveInterval = TimeSpan.FromMinutes(5), null),
            ("StreamKeepAliveInterval=99ms", o => o.StreamKeepAliveInterval = TimeSpan.FromMilliseconds(99), "Agent.StreamKeepAliveInterval "),
            ("StreamKeepAliveInterval=5min+1ms", o => o.StreamKeepAliveInterval = TimeSpan.FromMinutes(5) + TimeSpan.FromMilliseconds(1), "Agent.StreamKeepAliveInterval ")
        };

        foreach (var (name, apply, expectedPrefix) in boundaries)
        {
            var options = new AgentOptions
            {
                Models = [new AgentModelConfig { Id = "m", InferenceModel = "x" }],
                DefaultModelId = "m",
                EmbeddingBaseUrl = null
            };
            apply(options);
            var result = AgentOptionsValidator.Validate(options);

            if (expectedPrefix is null)
                Check(result.Count == 0, $"{name}: accepted endpoint was rejected: {string.Join("; ", result)}");
            else
                Check(result.Count == 1 && result[0].StartsWith(expectedPrefix, StringComparison.Ordinal),
                    $"{name}: expected one error starting with '{expectedPrefix}', got [{string.Join("; ", result)}]");
        }

        var nullAgent = ToolAgentConfigValidator.Validate(new ToolAgentConfig { Agent = null! });
        Check(nullAgent.Contains("Agent is required"), $"A null Agent section was not rejected: [{string.Join("; ", nullAgent)}]");

        // Settings of a disabled agent are not validated (the tools API must not fail over them); enabled, they are.
        var stale = new AgentOptions { Enabled = false, InferenceBaseUrl = "", DefaultModelId = "retired-model" };
        var disabledErrors = ToolAgentConfigValidator.Validate(new ToolAgentConfig { Agent = stale });
        Check(disabledErrors.Count == 0, $"Settings of a disabled agent failed plugin validation: [{string.Join("; ", disabledErrors)}]");
        stale.Enabled = true;
        var enabledErrors = ToolAgentConfigValidator.Validate(new ToolAgentConfig { Agent = stale });
        Check(enabledErrors.Any(e => e.StartsWith("Agent.InferenceBaseUrl", StringComparison.Ordinal)) &&
              enabledErrors.Any(e => e.Contains("DefaultModelId 'retired-model'", StringComparison.Ordinal)),
            $"The same settings with the agent enabled were not rejected: [{string.Join("; ", enabledErrors)}]");

        sw.Stop();
        return Task.FromResult(new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Agent options validation accepts valid settings and reports invalid ones" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors)));
    }
}
