using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.AiCounsel.Instructions;

/// <summary>
/// Documentation and setup instructions for the AI Counsel plugin — multi-model
/// deliberation where AI models debate and converge on recommendations via ZeroRouter.
/// </summary>
public static class AiCounselInstructions
{
    public static List<PluginInstruction> GetAll() =>
    [
        .. GetSetupInstructions(),
        .. GetUsageInstructions(),
        .. GetConfigInstructions(),
        .. GetTroubleshootingInstructions(),
        .. GetApiInstructions()
    ];

    public static List<PluginInstruction> GetSetupInstructions() =>
    [
        new(
            Title: "Prerequisites",
            Content: """
                AI Counsel requires:

                1. **Python 3.11+** with a virtual environment
                2. **ZeroRouter** running on http://localhost:5256 (routes all model requests)
                3. The ai-counsel repository cloned locally

                The plugin manages the Python process — no manual server startup needed.
                """,
            Category: InstructionCategory.Setup,
            Order: 1),
        new(
            Title: "Install AI Counsel",
            Content: """
                The ai-counsel Python server should already be installed at:
                `C:\Users\joelf\source\repos\ai-counsel`

                If not, clone and set up:

                ```bash
                cd ~/source/repos
                git clone https://github.com/joelfuller2016/source-ai-counsel.git ai-counsel
                cd ai-counsel
                python -m venv .venv
                .venv/Scripts/activate  # Windows
                pip install -r requirements.txt
                ```

                Optional (better convergence detection):
                ```bash
                pip install -r requirements-optional.txt
                ```
                """,
            Category: InstructionCategory.Setup,
            Order: 2),
        new(
            Title: "Ensure ZeroRouter is Running",
            Content: """
                AI Counsel routes ALL model requests through ZeroRouter. No direct
                CLI tools (claude, codex, gemini) are used.

                1. Start ZeroRouter (default: http://localhost:5256)
                2. Verify: `curl http://localhost:5256/health`
                3. Ensure at least one AI provider is configured

                Available models via ZeroRouter:
                - auto (best available)
                - deepseek-ai/DeepSeek-V3.2 (flagship)
                - deepseek-ai/DeepSeek-R1 (reasoning)
                - Qwen/Qwen3-235B-A22B (flagship)
                - Qwen/Qwen3-Coder-480B-A35B-Instruct (coding)
                - meta-llama/Llama-3.3-70B-Instruct (general)
                - mistralai/mistral-large-3-675b-instruct-2512 (flagship)
                - nvidia/llama-3.3-nemotron-super-49b-v1 (balanced)
                """,
            Category: InstructionCategory.Setup,
            Order: 3),
        new(
            Title: "Configure the Plugin",
            Content: """
                Add to appsettings.json under "Plugins":

                ```json
                {
                  "Plugins": {
                    "AiCounsel": {
                      "Enabled": true,
                      "LocalPath": "C:\\Users\\joelf\\source\\repos\\ai-counsel",
                      "PythonPath": "C:\\Users\\joelf\\source\\repos\\ai-counsel\\.venv\\Scripts\\python.exe",
                      "ZeroRouterUrl": "http://localhost:5256",
                      "DefaultModel": "auto",
                      "DefaultRounds": 2,
                      "TimeoutSeconds": 120
                    }
                  }
                }
                ```
                """,
            Category: InstructionCategory.Setup,
            Order: 4)
    ];

    public static List<PluginInstruction> GetUsageInstructions() =>
    [
        new(
            Title: "Run a Deliberation",
            Content: """
                POST /api/ai-counsel/deliberate
                ```json
                {
                  "question": "Should we use PostgreSQL or MongoDB for our user data store?",
                  "mode": "quick",
                  "rounds": 2
                }
                ```

                Models debate the question across multiple rounds. Each model sees
                previous responses and refines its position. The result includes
                individual responses, voting results, convergence status, and a
                consensus summary.

                Modes:
                - "quick" - 2 rounds, fast convergence (default)
                - "thorough" - 3+ rounds, deeper analysis
                - "evidence" - Models use tools (read_file, search_code) to gather evidence
                """,
            Category: InstructionCategory.Usage,
            Order: 1),
        new(
            Title: "Specify Participants",
            Content: """
                Override which models participate in the deliberation:

                ```json
                {
                  "question": "Best approach for caching in our API?",
                  "participants": [
                    { "model": "deepseek-ai/DeepSeek-V3.2", "adapter": "zerorouter" },
                    { "model": "Qwen/Qwen3-235B-A22B", "adapter": "zerorouter" },
                    { "model": "meta-llama/Llama-3.3-70B-Instruct", "adapter": "zerorouter" }
                  ],
                  "rounds": 3
                }
                ```

                Using diverse models improves deliberation quality — each brings
                different training data and reasoning approaches.
                """,
            Category: InstructionCategory.Usage,
            Order: 2),
        new(
            Title: "Project-Scoped Deliberation",
            Content: """
                Pass a working directory so models can read your actual codebase
                during evidence-based deliberation:

                ```json
                {
                  "question": "How should we refactor the authentication middleware?",
                  "workingDirectory": "C:\\Users\\joelf\\ToolGateway",
                  "mode": "evidence",
                  "rounds": 2
                }
                ```

                In evidence mode, models can use tools:
                - `read_file` - Read source files
                - `search_code` - Search with regex patterns
                - `list_files` - List files by glob pattern
                - `run_command` - Run safe read-only commands (ls, grep, find, cat)

                Tool results are visible to ALL participants in subsequent rounds.
                """,
            Category: InstructionCategory.Usage,
            Order: 3),
        new(
            Title: "Check Status",
            Content: """
                GET /api/ai-counsel/status

                Returns:
                - Installed: whether the Python server is available
                - LocalPath: where ai-counsel is installed
                - ZeroRouterAvailable: whether the model router is reachable
                - DefaultModel, DefaultRounds, TimeoutSeconds: current settings
                """,
            Category: InstructionCategory.Usage,
            Order: 4),
        new(
            Title: "List Available Models",
            Content: """
                GET /api/ai-counsel/models

                Returns all ZeroRouter models configured for deliberation with
                their tier classification (flagship, reasoning, coding, general, balanced).
                Requires ZeroRouter to be running.
                """,
            Category: InstructionCategory.Usage,
            Order: 5)
    ];

    public static List<PluginInstruction> GetConfigInstructions() =>
    [
        new(
            Title: "Configuration Reference",
            Content: """
                appsettings.json > Plugins > AiCounsel:

                - Enabled: true/false — Enable or disable the plugin
                - LocalPath: Path to ai-counsel Python project
                - PythonPath: Path to the Python venv executable
                - ZeroRouterUrl: Base URL of ZeroRouter (default: http://localhost:5256)
                - DefaultModel: Model for auto-selection, "auto" recommended (default: auto)
                - DefaultRounds: Number of debate rounds (default: 2)
                - TimeoutSeconds: Max time per deliberation (default: 120)
                - RepositoryUrl: Git URL for auto-cloning (optional)
                - PostInstallCommand: Post-clone setup command (optional)
                """,
            Category: InstructionCategory.Configuration,
            Order: 1),
        new(
            Title: "Model Selection Strategy",
            Content: """
                For best deliberation results, use diverse models:

                | Strategy | Models | Best For |
                |----------|--------|----------|
                | Quick consensus | 2x auto | Fast decisions |
                | Diverse debate | DeepSeek V3.2 + Qwen3 235B + Llama 70B | Architecture decisions |
                | Deep reasoning | DeepSeek R1 + Qwen3 235B | Complex tradeoffs |
                | Code review | Qwen3 Coder 480B + DeepSeek V3.2 | Implementation choices |

                The "auto" model lets ZeroRouter pick the best available model,
                which may vary based on current provider health and latency.
                """,
            Category: InstructionCategory.Configuration,
            Order: 2),
        new(
            Title: "Convergence Detection",
            Content: """
                AI Counsel detects when models reach consensus and can stop early:

                - **Converged** (>=85% similarity): Models agree, debate stops
                - **Refining** (40-85%): Models narrowing toward agreement
                - **Diverging** (<40%): Models disagree significantly
                - **Impasse**: Models stuck in disagreement

                Voting outcomes override semantic similarity:
                - 3-0 unanimous vote -> "unanimous_consensus"
                - 2-1 majority vote -> "majority_decision"

                Enhanced convergence requires `sentence-transformers` (optional install).
                Falls back to TF-IDF or Jaccard similarity without it.
                """,
            Category: InstructionCategory.Configuration,
            Order: 3)
    ];

    public static List<PluginInstruction> GetTroubleshootingInstructions() =>
    [
        new(
            Title: "ZeroRouter Not Reachable",
            Content: """
                If /api/ai-counsel/status shows ZeroRouterAvailable: false:

                1. Verify ZeroRouter is running: `curl http://localhost:5256/health`
                2. Check the configured ZeroRouterUrl matches the actual address
                3. Check Windows Firewall is not blocking port 5256
                4. Review ZeroRouter logs for provider connection errors
                5. Ensure at least one AI provider is configured in ZeroRouter
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 1),
        new(
            Title: "Python Server Errors",
            Content: """
                If deliberations fail with process errors:

                1. Verify Python venv: `.venv\Scripts\python.exe -c "import server; print('OK')"`
                2. Check the LocalPath in config points to the correct directory
                3. Check the PythonPath points to the venv Python, not system Python
                4. Re-install dependencies: `pip install -r requirements.txt`
                5. Check `mcp_server.log` in the ai-counsel directory for detailed errors
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 2),
        new(
            Title: "Deliberation Timeouts",
            Content: """
                If deliberations time out:

                1. Increase TimeoutSeconds in config (default: 120)
                2. Reduce rounds (2 is usually sufficient)
                3. Use "quick" mode instead of "evidence" (avoids tool execution overhead)
                4. Check ZeroRouter model latency — some models are slower
                5. Use faster models (Nemotron 49B, Llama 70B) instead of large ones (675B)
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 3),
        new(
            Title: "Poor Convergence Quality",
            Content: """
                If deliberation results seem low quality:

                1. Install sentence-transformers: `pip install -r requirements-optional.txt`
                   (Upgrades from TF-IDF to semantic similarity for convergence detection)
                2. Use 3 diverse models instead of 2 identical ones
                3. Increase rounds to 3 for complex questions
                4. Use evidence mode with workingDirectory for code-related questions
                5. Frame questions clearly with specific constraints
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 4)
    ];

    public static List<PluginInstruction> GetApiInstructions() =>
    [
        new(
            Title: "API Endpoints",
            Content: """
                POST /api/ai-counsel/deliberate   - Run multi-model deliberation
                GET  /api/ai-counsel/status        - Check installation and ZeroRouter connectivity
                GET  /api/ai-counsel/models        - List available deliberation models

                The deliberate endpoint accepts:
                - question (required): The topic for deliberation
                - mode: "quick" | "thorough" | "evidence" (default: quick)
                - rounds: Number of debate rounds (default: 2)
                - workingDirectory: Project path for evidence-based deliberation
                - participants: Array of {model, adapter} for specific model selection
                """,
            Category: InstructionCategory.Api,
            Order: 1),
        new(
            Title: "MCP Server Integration",
            Content: """
                AI Counsel also runs as an MCP server for direct Claude Code integration.

                Configure in ~/.mcp.json:
                ```json
                {
                  "mcpServers": {
                    "ai-counsel": {
                      "command": "C:\\Users\\joelf\\source\\repos\\ai-counsel\\.venv\\Scripts\\python.exe",
                      "args": ["C:\\Users\\joelf\\source\\repos\\ai-counsel\\server.py"],
                      "env": { "PYTHONPATH": "C:\\Users\\joelf\\source\\repos\\ai-counsel" }
                    }
                  }
                }
                ```

                MCP tools exposed:
                - `deliberate` — Run deliberation with working_directory context
                - `query_decisions` — Search past deliberation decisions
                - `list_models` — Show available models per adapter
                - `set_session_models` — Override models for current session
                - `get_quality_metrics` — Quality statistics
                - `reload_config` — Hot-reload config.yaml
                """,
            Category: InstructionCategory.Api,
            Order: 2)
    ];
}
