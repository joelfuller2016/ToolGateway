using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.SelfImprover.Instructions;

/// <summary>
/// Documentation and setup instructions for the Self-Improver AI plugin.
/// </summary>
public static class SelfImproverInstructions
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
            Title: "Ensure ZeroRouter is Running",
            Content: """
                The Self-Improver AI plugin requires a running ZeroRouter instance to
                provide OpenAI-compatible chat completions for all AI operations.

                1. Start ZeroRouter (default: http://localhost:5256)
                2. Verify it is running: `curl http://localhost:5256/health`
                3. Ensure at least one AI provider is configured in ZeroRouter

                The plugin calls ZeroRouter's /v1/chat/completions endpoint
                for refine loops, evaluation, reflection, research, and chat.
                """,
            Category: InstructionCategory.Setup,
            Order: 1),
        new(
            Title: "Configure the Plugin",
            Content: """
                Add the Self-Improver configuration to your appsettings.json:

                ```json
                {
                  "Plugins": {
                    "SelfImprover": {
                      "Enabled": true,
                      "ZeroRouterUrl": "http://localhost:5256",
                      "DefaultModel": "auto",
                      "MaxRefineIterations": 3,
                      "ScoreThreshold": 80,
                      "Temperature": 0.7,
                      "MaxTokens": 4096,
                      "EnableResearch": true,
                      "EnableMemory": true,
                      "LogRetentionDays": 30,
                      "ResearchCacheTTLHours": 24,
                      "TimeoutSeconds": 120
                    }
                  }
                }
                ```

                The "auto" model setting lets ZeroRouter select the best available model.
                """,
            Category: InstructionCategory.Setup,
            Order: 2)
    ];

    public static List<PluginInstruction> GetUsageInstructions() =>
    [
        new(
            Title: "Self-Refine Loop",
            Content: """
                POST /api/self-improver/refine
                ```json
                {
                  "input": "Write a Python function that sorts a list of dictionaries by a key",
                  "criteria": "correctness, readability, efficiency",
                  "maxIterations": 3
                }
                ```

                The refine loop generates output, critiques it, improves it, and repeats
                until the score threshold is met or max iterations are exhausted.
                Returns the best output with full iteration history.
                """,
            Category: InstructionCategory.Usage,
            Order: 1),
        new(
            Title: "Reflect on Failures",
            Content: """
                POST /api/self-improver/reflect
                ```json
                {
                  "appName": "job-scraper",
                  "taskType": "parsing",
                  "error": "Failed to extract salary from job posting HTML",
                  "context": "The salary was in a non-standard format: $50k-70k"
                }
                ```

                Generates a structured reflection with root cause analysis and
                suggested fixes. Reflections are stored for future recall.
                """,
            Category: InstructionCategory.Usage,
            Order: 2),
        new(
            Title: "Learn from Experience",
            Content: """
                POST /api/self-improver/learn
                ```json
                {
                  "appName": "resume-matcher",
                  "taskType": "scoring",
                  "input": "Score this resume...",
                  "output": "Score: 85, matching keywords: ...",
                  "success": true
                }
                ```

                On success, extracts a reusable skill. On failure, generates a reflection.
                Both are stored for future recall via the /recall endpoint.
                """,
            Category: InstructionCategory.Usage,
            Order: 3),
        new(
            Title: "Evolve Prompts",
            Content: """
                POST /api/self-improver/prompts/evolve
                ```json
                {
                  "appName": "resume-matcher",
                  "taskType": "scoring",
                  "currentPrompt": "Score this resume against the job description...",
                  "testCases": [
                    { "input": "Resume: ... Job: ...", "expectedOutput": "Score: 75+" }
                  ],
                  "metric": "accuracy"
                }
                ```

                Uses OPRO-style optimization to generate variant prompts, evaluate each
                against test cases, and save the best performer as a new version.
                """,
            Category: InstructionCategory.Usage,
            Order: 4),
        new(
            Title: "Check Service Status",
            Content: """
                GET /api/self-improver/status

                Returns ZeroRouter connectivity, current configuration, and
                aggregate statistics (total logs, reflections, skills, prompts, etc.).
                """,
            Category: InstructionCategory.Usage,
            Order: 5)
    ];

    public static List<PluginInstruction> GetConfigInstructions() =>
    [
        new(
            Title: "Configuration Reference",
            Content: """
                appsettings.json > Plugins > SelfImprover:

                - Enabled: true/false - Enable or disable the plugin
                - ZeroRouterUrl: Base URL of ZeroRouter (default: http://localhost:5256)
                - DefaultModel: AI model to use, "auto" lets ZeroRouter choose (default: auto)
                - MaxRefineIterations: Max refine loop iterations (default: 3)
                - ScoreThreshold: Score to stop refining early (default: 80)
                - Temperature: 0.0-2.0, higher = more creative (default: 0.7)
                - MaxTokens: Max tokens per completion (default: 4096)
                - EnableResearch: Enable research endpoint (default: true)
                - EnableMemory: Enable memory subsystem (default: true)
                - LogRetentionDays: Days to keep process logs (default: 30)
                - ResearchCacheTTLHours: Research cache lifetime (default: 24)
                - TimeoutSeconds: Max wait for AI completion (default: 120)
                """,
            Category: InstructionCategory.Configuration,
            Order: 1)
    ];

    public static List<PluginInstruction> GetTroubleshootingInstructions() =>
    [
        new(
            Title: "ZeroRouter Not Reachable",
            Content: """
                If /api/self-improver/status shows ZeroRouterAvailable: false:

                1. Verify ZeroRouter is running: `curl http://localhost:5256/health`
                2. Check the configured ZeroRouterUrl matches the actual ZeroRouter address
                3. Check Windows Firewall is not blocking the port
                4. Review ZeroRouter logs for provider connection errors
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 1),
        new(
            Title: "Refine Loop Not Improving",
            Content: """
                If the refine loop score does not improve across iterations:

                1. Provide more specific criteria in the refine request
                2. Increase MaxRefineIterations to allow more attempts
                3. Lower the ScoreThreshold if the task is inherently difficult
                4. Try a different model (some models are better at self-critique)
                5. Check the iteration history in the response for patterns
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 2),
        new(
            Title: "Timeout Issues",
            Content: """
                For complex operations that cause timeouts:

                1. Increase TimeoutSeconds in the plugin configuration (default: 120)
                2. Use a faster model for iterative operations like refine
                3. Reduce MaxRefineIterations for time-sensitive operations
                4. For prompt evolution, reduce the number of test cases
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 3)
    ];

    public static List<PluginInstruction> GetApiInstructions() =>
    [
        new(
            Title: "API Endpoints",
            Content: """
                POST /api/self-improver/refine           - Self-refine loop: generate, critique, improve
                POST /api/self-improver/reflect           - Generate reflection on a failure
                GET  /api/self-improver/reflections       - List reflections with filters
                POST /api/self-improver/evaluate          - Score output against criteria (0-100)
                POST /api/self-improver/learn             - Store a lesson (skill or reflection)
                POST /api/self-improver/recall            - Get context for an upcoming task
                POST /api/self-improver/research          - Research a topic with caching
                POST /api/self-improver/chat              - Chat completion (sync or SSE stream)
                GET  /api/self-improver/skills            - List learned skills
                POST /api/self-improver/skills            - Create a reusable skill
                GET  /api/self-improver/prompts           - List prompt versions
                POST /api/self-improver/prompts/evolve    - OPRO-style prompt evolution
                GET  /api/self-improver/plans             - List improvement plans
                POST /api/self-improver/plans             - Create an improvement plan
                PUT  /api/self-improver/plans/{id}        - Update an improvement plan
                GET  /api/self-improver/logs              - Query process logs
                GET  /api/self-improver/memory            - Query memory entries
                POST /api/self-improver/memory            - Store a memory entry
                GET  /api/self-improver/settings          - Get all settings
                PUT  /api/self-improver/settings          - Update settings
                GET  /api/self-improver/status            - Health check with stats
                """,
            Category: InstructionCategory.Api,
            Order: 1)
    ];
}
