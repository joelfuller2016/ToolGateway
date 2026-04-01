using ToolGateway.Contracts;

namespace ToolGateway.Plugins.AiCounsel;

/// <summary>
/// Configuration for the AI Counsel plugin — multi-model deliberation via MCP server.
/// </summary>
public sealed class AiCounselConfig : IPluginConfig
{
    /// <inheritdoc />
    public bool Enabled { get; set; } = true;

    /// <inheritdoc />
    public string? RepositoryUrl { get; set; } = "https://github.com/joelfuller2016/source-ai-counsel.git";

    /// <inheritdoc />
    public string? LocalPath { get; set; } = @"C:\Users\joelf\source\repos\ai-counsel";

    /// <inheritdoc />
    public string? Version { get; set; }

    /// <inheritdoc />
    public string? PostInstallCommand { get; set; } = "pip install -r requirements.txt";

    /// <summary>
    /// Python executable path for the ai-counsel venv.
    /// </summary>
    public string PythonPath { get; set; } = @"C:\Users\joelf\source\repos\ai-counsel\.venv\Scripts\python.exe";

    /// <summary>
    /// Base URL of ZeroRouter for model routing.
    /// </summary>
    public string ZeroRouterUrl { get; set; } = "http://localhost:5256";

    /// <summary>
    /// Default model for deliberation participants. "auto" lets ZeroRouter pick.
    /// </summary>
    public string DefaultModel { get; set; } = "auto";

    /// <summary>
    /// Default number of deliberation rounds.
    /// </summary>
    public int DefaultRounds { get; set; } = 2;

    /// <summary>
    /// Timeout in seconds per deliberation round.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 120;
}
