using ToolGateway.Contracts;

namespace ToolGateway.Plugins.ResumeMatcherAI;

/// <summary>
/// Configuration for the Resume Matcher AI plugin, controlling ZeroRouter connectivity,
/// model selection, and request parameters.
/// </summary>
public sealed class ResumeMatcherConfig : IPluginConfig
{
    /// <inheritdoc />
    public bool Enabled { get; set; } = false;

    /// <inheritdoc />
    public string? RepositoryUrl { get; set; }

    /// <inheritdoc />
    public string? LocalPath { get; set; }

    /// <inheritdoc />
    public string? Version { get; set; }

    /// <inheritdoc />
    public string? PostInstallCommand { get; set; }

    /// <summary>
    /// Base URL of the ZeroRouter OpenAI-compatible API.
    /// </summary>
    public string ZeroRouterUrl { get; set; } = "http://localhost:5256";

    /// <summary>
    /// Model to use for AI completions. Use "auto" to let ZeroRouter select the best available model.
    /// </summary>
    public string Model { get; set; } = "auto";

    /// <summary>
    /// Temperature for AI completions. Lower values produce more deterministic output.
    /// </summary>
    public double Temperature { get; set; } = 0.3;

    /// <summary>
    /// Maximum time in seconds to wait for a ZeroRouter completion request to finish.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 60;
}
