using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.RxResume.Instructions;

public static class RxResumeInstructions
{
    public static List<PluginInstruction> GetAll() =>
    [
        .. GetSetupInstructions(),
        .. GetUsageInstructions(),
        .. GetConfigurationInstructions(),
        .. GetTroubleshootingInstructions(),
        .. GetApiInstructions()
    ];

    public static List<PluginInstruction> GetSetupInstructions() =>
    [
        new("Prerequisites",
            "Requires Docker with Compose support. The plugin manages 4 containers: app, PostgreSQL, Browserless Chrome, and SeaweedFS (S3-compatible storage).",
            InstructionCategory.Setup, 1),
        new("Automatic Setup",
            "On startup, the plugin generates a compose.yml in ~/.rxresume-data, pulls images, and starts the stack. First start takes 2-5 minutes for image downloads.",
            InstructionCategory.Setup, 2),
        new("API Key Setup",
            "After first start: open http://localhost:3010, create an account, go to Settings > API Keys, create a key, and add it to appsettings.json as RxResume.ApiKey. This enables the ToolGateway API proxy.",
            InstructionCategory.Setup, 3)
    ];

    public static List<PluginInstruction> GetUsageInstructions() =>
    [
        new("List Resumes", "GET /api/rxresume/resumes — returns all resumes for the authenticated user.", InstructionCategory.Usage, 1),
        new("Export PDF", "GET /api/rxresume/resumes/{id}/pdf — generates and returns a PDF download URL.", InstructionCategory.Usage, 2),
        new("Duplicate Resume", "POST /api/rxresume/resumes/{id}/duplicate — creates a copy for tailoring to a specific job.", InstructionCategory.Usage, 3)
    ];

    public static List<PluginInstruction> GetConfigurationInstructions() =>
    [
        new("Configuration Reference", """
            ```json
            {
              "RxResume": {
                "Enabled": true,
                "HostPort": 3010,
                "AppImage": "amruthpillai/reactive-resume:latest",
                "ComposeProjectName": "rxresume",
                "ContainerAutoStart": true,
                "PullOnStart": true,
                "DataDir": "~/.rxresume-data",
                "PostgresPassword": "postgres",
                "AuthSecret": "generate-with-openssl-rand-hex-32",
                "BrowserlessToken": "1234567890",
                "ApiKey": null,
                "DashboardUrl": "http://localhost:3010"
              }
            }
            ```
            """, InstructionCategory.Configuration, 1)
    ];

    public static List<PluginInstruction> GetTroubleshootingInstructions() =>
    [
        new("Stack Not Starting",
            "Check: docker compose version, port 3010 availability, docker logs. Use GET /api/rxresume/logs for stack output.",
            InstructionCategory.Troubleshooting, 1),
        new("API Returns 401",
            "API key not set or expired. Create a new key in the RxResume dashboard under Settings > API Keys.",
            InstructionCategory.Troubleshooting, 2),
        new("PDF Generation Fails",
            "Check the Browserless container is running. It needs port 3000 internally. Check docker logs for the browserless container.",
            InstructionCategory.Troubleshooting, 3)
    ];

    public static List<PluginInstruction> GetApiInstructions() =>
    [
        new("GET /api/rxresume/resumes", "Lists all resumes (metadata only, no full data). Requires x-api-key.", InstructionCategory.Api, 1),
        new("GET /api/rxresume/resumes/{id}", "Gets a single resume with full section data.", InstructionCategory.Api, 2),
        new("POST /api/rxresume/resumes", "Creates a new resume. Body: {name, slug?, tags?}.", InstructionCategory.Api, 3),
        new("POST /api/rxresume/resumes/{id}/duplicate", "Duplicates a resume for job-specific tailoring.", InstructionCategory.Api, 4),
        new("GET /api/rxresume/resumes/{id}/pdf", "Exports resume as PDF. Returns {url} for download.", InstructionCategory.Api, 5),
        new("GET /api/rxresume/resumes/{id}/statistics", "Gets view/download counts for a resume.", InstructionCategory.Api, 6),
        new("DELETE /api/rxresume/resumes/{id}", "Permanently deletes a resume and associated files.", InstructionCategory.Api, 7)
    ];
}
