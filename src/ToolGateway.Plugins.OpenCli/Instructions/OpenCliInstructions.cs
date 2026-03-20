using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.OpenCli.Instructions;

/// <summary>
/// Provides documentation instructions for the OpenCLI plugin covering setup, usage,
/// configuration, and troubleshooting.
/// </summary>
public static class OpenCliInstructions
{
    /// <summary>
    /// Returns all plugin instructions across every category.
    /// </summary>
    public static List<PluginInstruction> GetAll() =>
    [
        .. GetSetupInstructions(),
        .. GetUsageInstructions(),
        .. GetConfigurationInstructions(),
        .. GetTroubleshootingInstructions()
    ];

    public static List<PluginInstruction> GetSetupInstructions() =>
    [
        new PluginInstruction(
            Title: "Install Node.js",
            Content: """
                OpenCLI requires Node.js 18 or later.

                1. Download from https://nodejs.org/
                2. Install with default options
                3. Verify: `node --version` and `npm --version`
                """,
            Category: InstructionCategory.Setup,
            Order: 1),

        new PluginInstruction(
            Title: "Install OpenCLI",
            Content: """
                Install the OpenCLI package globally via npm:

                ```bash
                npm install -g @jackwener/opencli
                ```

                Verify the installation:

                ```bash
                opencli --version
                ```
                """,
            Category: InstructionCategory.Setup,
            Order: 2),

        new PluginInstruction(
            Title: "Load Chrome Extension",
            Content: """
                The OpenCLI Chrome extension bridges browser automation with the CLI daemon.

                1. Clone the repository: `git clone https://github.com/jackwener/opencli.git`
                2. Open Chrome and navigate to `chrome://extensions`
                3. Enable "Developer mode" in the top-right corner
                4. Click "Load unpacked" and select the `extension` folder from the cloned repo
                5. Pin the OpenCLI extension to the toolbar
                """,
            Category: InstructionCategory.Setup,
            Order: 3),

        new PluginInstruction(
            Title: "Start the Daemon",
            Content: """
                The ToolGateway plugin automatically starts the daemon when enabled.
                To start it manually:

                ```bash
                opencli daemon start --port 19825
                ```

                The daemon mediates between the gateway API and the Chrome extension.
                """,
            Category: InstructionCategory.Setup,
            Order: 4)
    ];

    public static List<PluginInstruction> GetUsageInstructions() =>
    [
        new PluginInstruction(
            Title: "Running Commands",
            Content: """
                Send a POST request to `/api/opencli/run` with:

                ```json
                {
                  "site": "hackernews",
                  "command": "top",
                  "args": ["10"],
                  "format": "json"
                }
                ```

                The `site` identifies the target website, `command` is the action to perform,
                `args` are positional arguments, and `format` controls output (json, text, table).
                """,
            Category: InstructionCategory.Usage,
            Order: 1),

        new PluginInstruction(
            Title: "Available Sites",
            Content: """
                List all available sites and commands:

                ```
                GET /api/opencli/commands
                ```

                Common built-in sites include:
                - `hackernews` - Hacker News (top stories, comments, search)
                - `github` - GitHub (repos, issues, PRs)
                - `stackoverflow` - Stack Overflow (questions, answers)

                Use the explore endpoint to add new sites.
                """,
            Category: InstructionCategory.Usage,
            Order: 2),

        new PluginInstruction(
            Title: "Exploring New Sites",
            Content: """
                To generate commands for a new website, POST to `/api/opencli/explore`:

                ```json
                {
                  "url": "https://example.com",
                  "siteName": "example"
                }
                ```

                This analyzes the site and generates a manifest with available actions.
                """,
            Category: InstructionCategory.Usage,
            Order: 3),

        new PluginInstruction(
            Title: "Output Formats",
            Content: """
                The `format` parameter controls output rendering:

                - `json` - Structured JSON (default, best for programmatic use)
                - `text` - Plain text output
                - `table` - ASCII table format
                - `csv` - Comma-separated values

                JSON format enables the `parsedData` field in the response.
                """,
            Category: InstructionCategory.Usage,
            Order: 4)
    ];

    public static List<PluginInstruction> GetConfigurationInstructions() =>
    [
        new PluginInstruction(
            Title: "Daemon Port",
            Content: """
                The daemon port defaults to 19825. Change it in your configuration:

                ```json
                {
                  "OpenCli": {
                    "DaemonPort": 19825
                  }
                }
                ```

                The Chrome extension must be configured to use the same port.
                """,
            Category: InstructionCategory.Configuration,
            Order: 1),

        new PluginInstruction(
            Title: "Command Timeout",
            Content: """
                Commands time out after 120 seconds by default. Adjust for long-running operations:

                ```json
                {
                  "OpenCli": {
                    "CommandTimeoutSeconds": 300
                  }
                }
                ```
                """,
            Category: InstructionCategory.Configuration,
            Order: 2),

        new PluginInstruction(
            Title: "Repository Path",
            Content: """
                The local repository path defaults to `~/.opencli-repo`. Override it:

                ```json
                {
                  "OpenCli": {
                    "LocalPath": "C:/tools/opencli"
                  }
                }
                ```

                This path is used for git pull updates and locating the daemon entry point.
                """,
            Category: InstructionCategory.Configuration,
            Order: 3),

        new PluginInstruction(
            Title: "Node.js Path",
            Content: """
                If Node.js is not on your PATH, specify its location explicitly:

                ```json
                {
                  "OpenCli": {
                    "NodePath": "C:/Program Files/nodejs/node.exe"
                  }
                }
                ```

                When null, the plugin auto-detects Node.js from the system PATH.
                """,
            Category: InstructionCategory.Configuration,
            Order: 4)
    ];

    public static List<PluginInstruction> GetTroubleshootingInstructions() =>
    [
        new PluginInstruction(
            Title: "Daemon Not Starting",
            Content: """
                If the daemon fails to start:

                1. Check Node.js is installed: `node --version`
                2. Check the daemon port is not in use: `netstat -ano | findstr 19825`
                3. Check the log output: `GET /api/opencli/logs`
                4. Try starting manually: `opencli daemon start --port 19825`
                5. Verify the local repo path exists and has node_modules installed
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 1),

        new PluginInstruction(
            Title: "Extension Not Connected",
            Content: """
                If the Chrome extension shows as disconnected:

                1. Ensure Chrome is running
                2. Check the extension is loaded at `chrome://extensions`
                3. Verify the extension is configured to connect to the correct port
                4. Reload the extension (disable and re-enable)
                5. Check the browser console for WebSocket connection errors
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 2),

        new PluginInstruction(
            Title: "Chrome Not Found",
            Content: """
                OpenCLI requires Chrome for browser automation commands:

                1. Install Google Chrome from https://www.google.com/chrome/
                2. Ensure Chrome is accessible on the system PATH
                3. For headless operation, Chrome 112+ supports `--headless=new`
                4. If using a custom Chrome path, set the CHROME_PATH environment variable
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 3),

        new PluginInstruction(
            Title: "Command Timeouts",
            Content: """
                If commands are timing out:

                1. Increase the timeout: set `CommandTimeoutSeconds` to a higher value
                2. Check network connectivity to the target site
                3. Ensure the Chrome extension is connected for browser-based commands
                4. Review daemon logs for errors: `GET /api/opencli/logs`
                5. Try running the command directly: `opencli <site> <command>`
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 4)
    ];
}
