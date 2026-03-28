using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.FlareSolverr.Instructions;

/// <summary>
/// Documentation and setup instructions for the FlareSolverr plugin.
/// </summary>
public static class FlareSolverrInstructions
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
            Title: "Download FlareSolverr",
            Content: """
                1. Go to https://github.com/FlareSolverr/FlareSolverr/releases
                2. Download flaresolverr_windows_x64.zip
                3. Extract to C:\Users\<you>\.flaresolverr\
                4. The plugin will auto-start flaresolverr.exe on gateway startup
                """,
            Category: InstructionCategory.Setup,
            Order: 1),
        new(
            Title: "Verify Installation",
            Content: """
                After extracting, check that flaresolverr.exe exists at the configured LocalPath.
                The plugin's /api/flaresolverr/status endpoint will report BinaryPath and any errors.
                """,
            Category: InstructionCategory.Setup,
            Order: 2)
    ];

    public static List<PluginInstruction> GetUsageInstructions() =>
    [
        new(
            Title: "Solve a Cloudflare-protected URL",
            Content: """
                POST /api/flaresolverr/solve
                {
                  "url": "https://example.com/protected-page",
                  "cmd": "request.get"
                }

                The response contains the full page HTML, cookies, and user-agent
                that can be reused for subsequent direct requests.
                """,
            Category: InstructionCategory.Usage,
            Order: 1),
        new(
            Title: "Use Sessions for Multi-Page Scraping",
            Content: """
                1. POST /api/flaresolverr/sessions to create a session
                2. Include the session ID in solve requests: { "session": "my-session" }
                3. DELETE /api/flaresolverr/sessions/{id} when done

                Sessions keep the browser open between requests, sharing cookies
                and state for sites that require multiple page visits.
                """,
            Category: InstructionCategory.Usage,
            Order: 2)
    ];

    public static List<PluginInstruction> GetConfigInstructions() =>
    [
        new(
            Title: "Configuration Reference",
            Content: """
                appsettings.json > Plugins > FlareSolverr:
                - Enabled: true/false
                - BaseUrl: FlareSolverr endpoint (default: http://localhost:8191)
                - LocalPath: Path to extracted FlareSolverr binary
                - TimeoutSeconds: Max solve wait time (default: 60)
                - AutoStart: Start binary on gateway startup (default: true)
                - Headless: Run browser headless (default: true)
                """,
            Category: InstructionCategory.Configuration,
            Order: 1)
    ];

    public static List<PluginInstruction> GetTroubleshootingInstructions() =>
    [
        new(
            Title: "FlareSolverr Not Starting",
            Content: """
                1. Check /api/flaresolverr/status for StartError details
                2. Ensure flaresolverr.exe exists at the configured LocalPath
                3. Try running flaresolverr.exe manually to see console output
                4. Check Windows Firewall isn't blocking port 8191
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 1)
    ];

    public static List<PluginInstruction> GetApiInstructions() =>
    [
        new(
            Title: "API Endpoints",
            Content: """
                GET  /api/flaresolverr/status              - Service health and version
                POST /api/flaresolverr/solve               - Solve a Cloudflare challenge
                GET  /api/flaresolverr/sessions            - List active sessions
                POST /api/flaresolverr/sessions            - Create a session
                DELETE /api/flaresolverr/sessions/{id}     - Destroy a session
                POST /api/flaresolverr/restart             - Restart the daemon
                """,
            Category: InstructionCategory.Api,
            Order: 1)
    ];
}
