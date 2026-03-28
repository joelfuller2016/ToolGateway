using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.ResumeMatcherAI.Instructions;

/// <summary>
/// Documentation and setup instructions for the Resume Matcher AI plugin.
/// </summary>
public static class ResumeMatcherInstructions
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
                The Resume Matcher AI plugin requires a running ZeroRouter instance to
                provide OpenAI-compatible chat completions.

                1. Start ZeroRouter (default: http://localhost:5256)
                2. Verify it is running: `curl http://localhost:5256/health`
                3. Ensure at least one AI provider is configured in ZeroRouter

                The plugin will call ZeroRouter's /v1/chat/completions endpoint
                for all resume analysis operations.
                """,
            Category: InstructionCategory.Setup,
            Order: 1),
        new(
            Title: "Configure the Plugin",
            Content: """
                Add the Resume Matcher AI configuration to your appsettings.json:

                ```json
                {
                  "Plugins": {
                    "ResumeMatcherAI": {
                      "Enabled": true,
                      "ZeroRouterUrl": "http://localhost:5256",
                      "Model": "auto",
                      "Temperature": 0.3,
                      "TimeoutSeconds": 60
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
            Title: "Score a Resume",
            Content: """
                POST /api/resume-matcher/score
                ```json
                {
                  "resumeText": "John Doe\nSenior Software Engineer\n5 years C#, .NET, Azure...",
                  "jobDescription": "We are looking for a Senior .NET Developer with 5+ years..."
                }
                ```

                Returns a score (0-100), summary, matching/missing keywords, strengths, and gaps.
                """,
            Category: InstructionCategory.Usage,
            Order: 1),
        new(
            Title: "Extract Keywords from a Job Description",
            Content: """
                POST /api/resume-matcher/keywords
                ```json
                {
                  "jobDescription": "We are looking for a Senior .NET Developer with 5+ years experience in C#, Azure, and microservices..."
                }
                ```

                Returns categorized keywords: required, preferred, technical skills, and soft skills.
                """,
            Category: InstructionCategory.Usage,
            Order: 2),
        new(
            Title: "Improve a Resume",
            Content: """
                POST /api/resume-matcher/improve
                ```json
                {
                  "resumeText": "John Doe\nSoftware Engineer\n3 years experience...",
                  "jobDescription": "Senior .NET Developer role requiring Azure and microservices...",
                  "focusArea": "technical skills"
                }
                ```

                Returns the improved resume text, list of changes applied,
                and estimated score improvement. The focusArea is optional;
                omit it to improve all areas.
                """,
            Category: InstructionCategory.Usage,
            Order: 3),
        new(
            Title: "Check Service Status",
            Content: """
                GET /api/resume-matcher/status

                Returns ZeroRouter connectivity status and current configuration:
                - ZeroRouterAvailable: whether the AI backend is reachable
                - Model, Temperature, TimeoutSeconds: current settings
                """,
            Category: InstructionCategory.Usage,
            Order: 4)
    ];

    public static List<PluginInstruction> GetConfigInstructions() =>
    [
        new(
            Title: "Configuration Reference",
            Content: """
                appsettings.json > Plugins > ResumeMatcherAI:

                - Enabled: true/false - Enable or disable the plugin
                - ZeroRouterUrl: Base URL of ZeroRouter (default: http://localhost:5256)
                - Model: AI model to use, "auto" lets ZeroRouter choose (default: auto)
                - Temperature: 0.0-2.0, lower = more deterministic (default: 0.3)
                - TimeoutSeconds: Max wait for AI completion (default: 60)
                """,
            Category: InstructionCategory.Configuration,
            Order: 1),
        new(
            Title: "Model Selection",
            Content: """
                The Model setting controls which AI model processes resume analysis.

                - "auto" - ZeroRouter selects the best available model (recommended)
                - "gpt-4o" - Use a specific OpenAI model
                - "claude-sonnet-4-20250514" - Use a specific Anthropic model
                - Any model ID supported by your ZeroRouter providers

                You can also override the model per-request by including a "model"
                field in the request body.
                """,
            Category: InstructionCategory.Configuration,
            Order: 2)
    ];

    public static List<PluginInstruction> GetTroubleshootingInstructions() =>
    [
        new(
            Title: "ZeroRouter Not Reachable",
            Content: """
                If /api/resume-matcher/status shows ZeroRouterAvailable: false:

                1. Verify ZeroRouter is running: `curl http://localhost:5256/health`
                2. Check the configured ZeroRouterUrl matches the actual ZeroRouter address
                3. Check Windows Firewall is not blocking the port
                4. Review ZeroRouter logs for provider connection errors
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 1),
        new(
            Title: "Model Errors",
            Content: """
                If requests return 422 or 503 errors:

                1. Check that ZeroRouter has at least one healthy AI provider configured
                2. If using a specific model, verify it is available in ZeroRouter's model list
                3. Try switching to "auto" model to let ZeroRouter pick an available model
                4. Check ZeroRouter's /v1/models endpoint for available models
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 2),
        new(
            Title: "Token Limit or Timeout Issues",
            Content: """
                For large resumes or job descriptions that cause timeouts:

                1. Increase TimeoutSeconds in the plugin configuration (default: 60)
                2. Use a model with a larger context window
                3. Trim the resume/job description to the most relevant sections
                4. If the AI response is truncated, try a model with higher max output tokens
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 3)
    ];

    public static List<PluginInstruction> GetApiInstructions() =>
    [
        new(
            Title: "API Endpoints",
            Content: """
                POST /api/resume-matcher/score       - Score a resume against a job description (0-100)
                POST /api/resume-matcher/keywords     - Extract ATS keywords from a job description
                POST /api/resume-matcher/improve      - Improve a resume to match a job description
                GET  /api/resume-matcher/status        - Check ZeroRouter connectivity and config
                """,
            Category: InstructionCategory.Api,
            Order: 1)
    ];
}
