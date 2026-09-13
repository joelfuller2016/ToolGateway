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

        sw.Stop();
        return Task.FromResult(new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Agent options validation accepts valid settings and reports invalid ones" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors)));
    }
}
