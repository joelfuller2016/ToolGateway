using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.LinkedInMcp.Instructions;

/// <summary>
/// Provides documentation instructions for the LinkedIn MCP Server plugin covering setup,
/// usage, configuration, troubleshooting, and API reference.
/// </summary>
public static class LinkedInMcpInstructions
{
    /// <summary>
    /// Returns all plugin instructions across every category.
    /// </summary>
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
        new PluginInstruction(
            Title: "Prerequisites",
            Content: """
                Before using the LinkedIn MCP Server, ensure the following are available:

                - **Python 3.10 or later** — download from https://www.python.org/downloads/
                  Verify with: `python --version`
                - **A LinkedIn account** — required for authenticated scraping. A free account works
                  for basic profile and job lookups; some endpoints work better with premium.
                - **Git** — required for ToolGateway to auto-clone the repository.
                  Verify with: `git --version`

                On Windows, you may need to use `py` instead of `python` in some commands.
                """,
            Category: InstructionCategory.Setup,
            Order: 1),

        new PluginInstruction(
            Title: "Clone and Install",
            Content: """
                ToolGateway automatically clones and installs the repository when the plugin is enabled.

                The plugin will:
                1. Clone https://github.com/stickerdaniel/linkedin-mcp-server to `~/.linkedin-mcp-repo`
                2. Run `pip install -r requirements.txt` in the cloned directory

                To perform this manually:

                ```bash
                git clone https://github.com/stickerdaniel/linkedin-mcp-server.git ~/.linkedin-mcp-repo
                cd ~/.linkedin-mcp-repo
                pip install -r requirements.txt
                ```

                After installation, verify the clone succeeded by checking `GET /api/linkedin-mcp/status`.
                """,
            Category: InstructionCategory.Setup,
            Order: 2),

        new PluginInstruction(
            Title: "Configuration",
            Content: """
                The LinkedIn MCP Server requires LinkedIn credentials via environment variables.
                Set these before running the server:

                **Windows (PowerShell):**
                ```powershell
                $env:LINKEDIN_EMAIL = "your.email@example.com"
                $env:LINKEDIN_PASSWORD = "yourpassword"
                ```

                **Linux / macOS:**
                ```bash
                export LINKEDIN_EMAIL="your.email@example.com"
                export LINKEDIN_PASSWORD="yourpassword"
                ```

                **Persistent (Windows):** Add to your system environment variables via
                Settings > System > Advanced System Settings > Environment Variables.

                Do not hardcode credentials in any configuration file checked into source control.
                """,
            Category: InstructionCategory.Setup,
            Order: 3)
    ];

    public static List<PluginInstruction> GetUsageInstructions() =>
    [
        new PluginInstruction(
            Title: "What It Does",
            Content: """
                The [LinkedIn MCP Server](https://github.com/stickerdaniel/linkedin-mcp-server) is a
                Python-based MCP (Model Context Protocol) server that exposes LinkedIn data to AI
                assistants such as Claude.

                It can:
                - Scrape **LinkedIn profiles** (name, headline, experience, education, skills)
                - Scrape **company pages** (overview, employees, recent posts)
                - Search and retrieve **job listings** from LinkedIn

                > **Note:** This is a documentation and auto-update plugin. The tool is cloned locally
                > at `~/.linkedin-mcp-repo` for reference and can be run manually, but ToolGateway
                > integration (proxying MCP requests through the gateway) is not yet active.
                """,
            Category: InstructionCategory.Usage,
            Order: 1),

        new PluginInstruction(
            Title: "How to Use with Claude",
            Content: """
                To use the LinkedIn MCP Server with Claude Desktop, add it to your MCP configuration:

                **claude_desktop_config.json** (macOS: `~/Library/Application Support/Claude/`,
                Windows: `%APPDATA%\Claude\`):

                ```json
                {
                  "mcpServers": {
                    "linkedin": {
                      "command": "python",
                      "args": ["C:/Users/<you>/.linkedin-mcp-repo/server.py"],
                      "env": {
                        "LINKEDIN_EMAIL": "your.email@example.com",
                        "LINKEDIN_PASSWORD": "yourpassword"
                      }
                    }
                  }
                }
                ```

                Replace the path with the actual `LocalPath` shown in `GET /api/linkedin-mcp/status`.
                Restart Claude Desktop after saving the config. LinkedIn tools will appear in Claude's
                available tools panel.
                """,
            Category: InstructionCategory.Usage,
            Order: 2),

        new PluginInstruction(
            Title: "Available MCP Tools",
            Content: """
                Once connected to Claude, the following MCP tools are available:

                | Tool | Description |
                |------|-------------|
                | `search_jobs` | Search LinkedIn job listings by keyword, location, and filters |
                | `get_profile` | Retrieve a LinkedIn profile by URL or public identifier |
                | `get_company` | Fetch company overview, headcount, and recent activity |
                | `get_job_details` | Get full description and requirements for a specific job posting |

                These tools are callable directly in Claude conversations. Example:
                > "Search LinkedIn for senior Python engineer roles in Seattle"

                Claude will invoke `search_jobs` with the appropriate parameters and return results.
                """,
            Category: InstructionCategory.Usage,
            Order: 3),

        new PluginInstruction(
            Title: "Example Workflows",
            Content: """
                **Job search and application preparation:**

                1. Ask Claude: "Find senior backend engineer jobs at fintech companies in New York"
                   → Claude calls `search_jobs` and returns a curated list

                2. Ask Claude: "Get the full details for the first job and tell me what skills to highlight"
                   → Claude calls `get_job_details` and analyzes the requirements against your profile

                3. Ask Claude: "Look up the hiring manager at Acme Corp and find their background"
                   → Claude calls `get_profile` for company contacts

                4. Ask Claude: "Summarize what Acme Corp does and what their culture is like"
                   → Claude calls `get_company` and synthesizes the response

                This workflow enables fully AI-assisted job research and application prep
                without leaving the Claude interface.
                """,
            Category: InstructionCategory.Usage,
            Order: 4)
    ];

    public static List<PluginInstruction> GetConfigurationInstructions() =>
    [
        new PluginInstruction(
            Title: "Environment Variables",
            Content: """
                The LinkedIn MCP Server reads credentials and behavior from environment variables:

                | Variable | Required | Description |
                |----------|----------|-------------|
                | `LINKEDIN_EMAIL` | Yes | LinkedIn account email address |
                | `LINKEDIN_PASSWORD` | Yes | LinkedIn account password |

                There are no optional tuning variables in the default configuration. Refer to the
                [repository README](https://github.com/stickerdaniel/linkedin-mcp-server) for any
                variables added in newer releases.

                **Security note:** Never commit credentials to source control. Use a dedicated
                LinkedIn account for automation to avoid risking your primary account.
                """,
            Category: InstructionCategory.Configuration,
            Order: 1),

        new PluginInstruction(
            Title: "Plugin Config Reference",
            Content: """
                All settings under the `LinkedInMcp` section in appsettings.json:

                ```json
                {
                  "LinkedInMcp": {
                    "Enabled": true,
                    "RepositoryUrl": "https://github.com/stickerdaniel/linkedin-mcp-server.git",
                    "LocalPath": "~/.linkedin-mcp-repo",
                    "Version": null,
                    "PostInstallCommand": "pip install -r requirements.txt"
                  }
                }
                ```

                | Field | Default | Description |
                |-------|---------|-------------|
                | `Enabled` | `true` | Set to `false` to disable the plugin entirely |
                | `RepositoryUrl` | GitHub URL | Source repository to clone |
                | `LocalPath` | `~/.linkedin-mcp-repo` | Where the repo is cloned on disk |
                | `Version` | `null` | Pin a git tag/branch; `null` uses the default branch |
                | `PostInstallCommand` | `pip install -r requirements.txt` | Runs after clone/pull |
                """,
            Category: InstructionCategory.Configuration,
            Order: 2)
    ];

    public static List<PluginInstruction> GetTroubleshootingInstructions() =>
    [
        new PluginInstruction(
            Title: "LinkedIn Rate Limiting",
            Content: """
                LinkedIn actively rate-limits and may block automated access.

                **Symptoms:** 429 responses, empty results, or CAPTCHA challenges.

                **Mitigation:**
                1. Add delays between requests — do not scrape in tight loops
                2. Use a residential proxy (set via environment if supported by the server)
                3. Use a dedicated LinkedIn account not linked to real professional activity
                4. Avoid scraping large volumes in a single session
                5. Check if LinkedIn has changed their anti-bot policies since the last repo update

                Refer to the [repository issues](https://github.com/stickerdaniel/linkedin-mcp-server/issues)
                for community-reported solutions to current blocking patterns.
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 1),

        new PluginInstruction(
            Title: "Login Issues",
            Content: """
                If the server fails to authenticate with LinkedIn:

                1. Verify `LINKEDIN_EMAIL` and `LINKEDIN_PASSWORD` are set correctly
                2. Try logging in manually in a browser to confirm the credentials work
                3. Check if LinkedIn is requiring email verification or 2FA — automated login
                   cannot complete interactive 2FA challenges
                4. If your account was flagged, you may need to verify it via LinkedIn's website
                   before automation will work again
                5. Consider using a separate LinkedIn account created specifically for automation
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 2),

        new PluginInstruction(
            Title: "Python Dependency Problems",
            Content: """
                If `pip install -r requirements.txt` fails or the server crashes on import:

                1. Verify Python 3.10+ is installed: `python --version`
                2. Upgrade pip before installing: `python -m pip install --upgrade pip`
                3. Install in a virtual environment to avoid conflicts:
                   ```bash
                   cd ~/.linkedin-mcp-repo
                   python -m venv .venv
                   .venv/Scripts/activate      # Windows
                   # source .venv/bin/activate  # Linux/macOS
                   pip install -r requirements.txt
                   ```
                4. Check for conflicting package versions: `pip check`
                5. Review the requirements.txt in the cloned repo for pinned versions that may
                   conflict with globally installed packages
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 3)
    ];

    public static List<PluginInstruction> GetApiInstructions() =>
    [
        new PluginInstruction(
            Title: "GitHub Repository",
            Content: """
                The LinkedIn MCP Server source code is hosted at:

                **https://github.com/stickerdaniel/linkedin-mcp-server**

                - **Author:** stickerdaniel
                - **License:** Apache-2.0
                - **Stars:** ~1,172
                - **Language:** Python

                Visit the repository for:
                - Full README and setup instructions
                - Issue tracker for bug reports and feature requests
                - Changelog and release notes
                - Contributing guidelines
                """,
            Category: InstructionCategory.Api,
            Order: 1),

        new PluginInstruction(
            Title: "Integration Status",
            Content: """
                **Current status: Documentation only — full integration coming soon.**

                This plugin currently provides:
                - Automatic git clone to `~/.linkedin-mcp-repo`
                - Automatic `pip install -r requirements.txt` after clone/pull
                - Documentation and setup instructions (this page)
                - Status endpoint: `GET /api/linkedin-mcp/status`

                **Not yet available:**
                - Proxying MCP protocol requests through ToolGateway
                - Managed server lifecycle (start/stop/restart via API)
                - Credential management through ToolGateway config

                To use the tool now, run it manually from the cloned repo and connect it
                directly to Claude Desktop as described in the "How to Use with Claude" section.
                """,
            Category: InstructionCategory.Api,
            Order: 2)
    ];
}
