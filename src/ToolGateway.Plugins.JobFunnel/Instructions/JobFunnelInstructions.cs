using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobFunnel.Instructions;

/// <summary>
/// Provides documentation instructions for the JobFunnel plugin covering setup,
/// usage, configuration, troubleshooting, and API reference.
/// </summary>
public static class JobFunnelInstructions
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
                JobFunnel requires:

                - **Python 3.8 or later** — download from https://www.python.org/downloads/
                  Verify with: `python --version`
                - **Git** — required for ToolGateway to auto-clone the repository.
                  Verify with: `git --version`
                - **Internet access** — JobFunnel scrapes Indeed, LinkedIn, and Glassdoor directly.
                  No API keys are required for basic operation.

                No browser or Selenium installation is needed. JobFunnel uses requests-based
                HTTP scraping rather than browser automation.
                """,
            Category: InstructionCategory.Setup,
            Order: 1),

        new PluginInstruction(
            Title: "Install",
            Content: """
                ToolGateway automatically clones and installs JobFunnel when the plugin is enabled.

                The plugin will:
                1. Clone https://github.com/PaulMcInnis/JobFunnel to `~/.jobfunnel-repo`
                2. Run `pip install -e .` in the cloned directory (installs in editable mode)

                To install manually:

                ```bash
                git clone https://github.com/PaulMcInnis/JobFunnel.git ~/.jobfunnel-repo
                cd ~/.jobfunnel-repo
                pip install -e .
                ```

                Verify the installation:
                ```bash
                funnel --version
                ```

                If `funnel` is not on your PATH after install, use:
                ```bash
                python -m jobfunnel --version
                ```
                """,
            Category: InstructionCategory.Setup,
            Order: 2),

        new PluginInstruction(
            Title: "YAML Config File",
            Content: """
                JobFunnel is driven by a YAML configuration file that you create before running searches.

                Create a file (e.g. `search_config.yaml`) with this minimal structure:

                ```yaml
                master_csv_file: "~/jobs.csv"

                search_terms:
                  - keywords:
                      - software engineer
                      - python developer
                    providers:
                      - indeed
                      - linkedin
                    max_listing_days: 14
                    desired_number_of_matches: 100

                delay:
                  algorithm: periodic
                  delay_seconds: 10
                  random: true
                  min_delay_seconds: 5
                ```

                Run a search with:
                ```bash
                funnel -s search_config.yaml
                ```

                The `master_csv_file` is created on first run and updated (with deduplication)
                on subsequent runs. Existing entries are preserved.
                """,
            Category: InstructionCategory.Setup,
            Order: 3)
    ];

    public static List<PluginInstruction> GetUsageInstructions() =>
    [
        new PluginInstruction(
            Title: "How It Works",
            Content: """
                JobFunnel is a CLI tool that scrapes job boards and outputs results to CSV.

                **Core workflow:**
                1. You provide a YAML config file describing keywords, location, providers, and limits
                2. JobFunnel scrapes each configured provider (Indeed, LinkedIn, Glassdoor)
                3. Results are written to a master CSV file with deduplication
                4. Re-running the same config merges new results into the existing CSV —
                   duplicate jobs (matched by ID or URL) are not added again
                5. Open the CSV in Excel, Google Sheets, or any spreadsheet to review and track

                **Why CSV + deduplication?**
                The design supports incremental searching. Run daily, and the CSV grows with
                new listings while you can mark rows as "applied", "rejected", or "saved"
                directly in your spreadsheet without losing that status on the next run.

                > **Note:** This is a documentation and auto-update plugin. ToolGateway clones
                > the repo to `~/.jobfunnel-repo` and keeps it updated. JobFunnel must be run
                > manually from the command line — ToolGateway does not execute searches.
                """,
            Category: InstructionCategory.Usage,
            Order: 1),

        new PluginInstruction(
            Title: "YAML Config Format",
            Content: """
                Full YAML configuration format with commonly used options:

                ```yaml
                # Output file — updated incrementally on each run
                master_csv_file: "~/jobs/my_job_search.csv"

                # One or more search term blocks
                search_terms:
                  - keywords:
                      - software engineer
                      - backend developer
                    # Location block (required for Indeed/Glassdoor, optional for LinkedIn)
                    city: Seattle
                    state: WA
                    country: USA
                    providers:
                      - indeed
                      - linkedin
                      - glassdoor
                    max_listing_days: 7       # Only jobs posted in the last N days
                    desired_number_of_matches: 50

                # Anti-blocking delay configuration
                delay:
                  algorithm: periodic         # periodic or random
                  delay_seconds: 10           # Base delay between requests
                  random: true                # Randomize within a range
                  min_delay_seconds: 5        # Minimum (when random: true)

                # Optional: filter out jobs matching these strings in title
                block_list_titles:
                  - senior staff
                  - vice president
                ```
                """,
            Category: InstructionCategory.Usage,
            Order: 2),

        new PluginInstruction(
            Title: "Running a Search",
            Content: """
                **Basic run:**
                ```bash
                funnel -s search_config.yaml
                ```

                **With verbose output:**
                ```bash
                funnel -s search_config.yaml -log-level debug
                ```

                **Output:** A CSV file at the path specified by `master_csv_file`.

                **CSV columns include:**
                - `title` — job title
                - `company` — company name
                - `location` — job location
                - `date` — posting date
                - `blurb` — job description snippet
                - `link` — direct URL to the job listing
                - `provider` — source site (indeed, linkedin, glassdoor)
                - `status` — editable: you can set "applied", "rejected", "saved", etc.

                **Incremental runs:** Run the same command again to append new listings.
                JobFunnel deduplicates by job ID, so running daily keeps the CSV growing
                without duplicates while preserving any `status` values you set manually.
                """,
            Category: InstructionCategory.Usage,
            Order: 3),

        new PluginInstruction(
            Title: "Output Format and Deduplication",
            Content: """
                The output CSV is designed for use in a spreadsheet as a personal job tracker.

                **Deduplication logic:**
                - On first run, the CSV is created with all found jobs
                - On subsequent runs, JobFunnel loads the existing CSV, scrapes new jobs,
                  and only appends jobs whose ID or URL is not already present
                - Your manual edits to the `status` column and any notes are preserved

                **Recommended spreadsheet workflow:**
                1. Open `jobs.csv` in Excel or Google Sheets
                2. Add a `status` column if not present (or edit the existing one)
                3. Mark rows: `applied`, `saved`, `rejected`, `phone_screen`, etc.
                4. Run `funnel -s config.yaml` daily to append new listings
                5. Re-open the CSV to review new entries — your existing statuses are untouched

                This gives you a rolling, deduplicated job search spreadsheet with zero manual
                copy-pasting from job boards.
                """,
            Category: InstructionCategory.Usage,
            Order: 4)
    ];

    public static List<PluginInstruction> GetConfigurationInstructions() =>
    [
        new PluginInstruction(
            Title: "YAML Config Reference",
            Content: """
                Complete field reference for the JobFunnel YAML configuration:

                | Field | Required | Description |
                |-------|----------|-------------|
                | `master_csv_file` | Yes | Path to the output CSV (created if absent) |
                | `search_terms[].keywords` | Yes | List of job title keywords to search |
                | `search_terms[].providers` | Yes | Sites: `indeed`, `linkedin`, `glassdoor` |
                | `search_terms[].city` | No | City for location-based search |
                | `search_terms[].state` | No | State/province abbreviation |
                | `search_terms[].country` | No | Country code (e.g., `USA`, `CA`) |
                | `search_terms[].max_listing_days` | No | Only jobs posted within N days |
                | `search_terms[].desired_number_of_matches` | No | Max results per search term |
                | `delay.algorithm` | No | `periodic` (fixed) or `random` |
                | `delay.delay_seconds` | No | Base delay between requests (default: 10) |
                | `delay.random` | No | Randomize delay within min/max range |
                | `delay.min_delay_seconds` | No | Minimum delay when random is true |
                | `block_list_titles` | No | Skip jobs containing these substrings in title |
                | `block_list_companies` | No | Skip jobs from these companies |

                Refer to the [repository README](https://github.com/PaulMcInnis/JobFunnel) for the
                full schema and any fields added in newer releases.
                """,
            Category: InstructionCategory.Configuration,
            Order: 1),

        new PluginInstruction(
            Title: "Provider-Specific Settings",
            Content: """
                Each provider (Indeed, LinkedIn, Glassdoor) may require slightly different
                configuration for location-based searches.

                **Indeed:** Works with `city`, `state`, `country`. US searches are most reliable.
                Indeed's scraping has become more aggressive in blocking automated access as of 2024.

                **LinkedIn:** Location is passed as a search string. May work with or without
                the `city`/`state` fields depending on the JobFunnel version. LinkedIn scraping
                works without authentication (public listings only).

                **Glassdoor:** Requires `city` and `country`. Glassdoor's anti-bot protection
                is moderate; increase `delay_seconds` if experiencing blocks.

                **Multi-provider example:**
                ```yaml
                search_terms:
                  - keywords:
                      - data engineer
                    city: Austin
                    state: TX
                    country: USA
                    providers:
                      - indeed
                      - glassdoor
                    max_listing_days: 14
                    desired_number_of_matches: 75
                ```
                """,
            Category: InstructionCategory.Configuration,
            Order: 2),

        new PluginInstruction(
            Title: "Delay and Anti-Blocking Configuration",
            Content: """
                JobFunnel has built-in delay support specifically to avoid triggering anti-bot
                measures on job boards. Configuring delays appropriately is important for
                reliable, long-term operation.

                **Periodic algorithm** (fixed delay):
                ```yaml
                delay:
                  algorithm: periodic
                  delay_seconds: 10
                ```

                **Random algorithm** (varied delay — recommended for mimicking human behavior):
                ```yaml
                delay:
                  algorithm: random
                  delay_seconds: 15     # Upper bound
                  random: true
                  min_delay_seconds: 5  # Lower bound
                ```

                **Recommended settings by provider:**
                | Provider | Recommended delay | Notes |
                |----------|-------------------|-------|
                | Indeed | 10–20 seconds | Indeed blocks aggressively; use longer delays |
                | LinkedIn | 5–10 seconds | Relatively tolerant for public data |
                | Glassdoor | 8–15 seconds | Moderate protection |

                If you encounter blocks, double your current delay values before retrying.
                """,
            Category: InstructionCategory.Configuration,
            Order: 3)
    ];

    public static List<PluginInstruction> GetTroubleshootingInstructions() =>
    [
        new PluginInstruction(
            Title: "Site Blocking",
            Content: """
                Job boards actively block scraping. Common signs of blocking:

                - Zero results returned for a valid search
                - HTTP 403 or 429 responses in the log
                - Results that look truncated or empty
                - Errors containing "blocked", "captcha", or "rate limit"

                **Fixes:**
                1. **Increase delays** — double `delay_seconds` and `min_delay_seconds`
                2. **Use random delays** — set `delay.random: true` to vary request timing
                3. **Reduce `desired_number_of_matches`** — fetching many pages at once is more
                   suspicious than fetching a few pages spread over time
                4. **Run less frequently** — daily runs are safer than hourly
                5. **Check the repo** — Indeed in particular has changed their scraping behavior;
                   check [open issues](https://github.com/PaulMcInnis/JobFunnel/issues) for patches
                6. **Use a VPN or proxy** — rotating IPs can help if your IP is flagged
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 1),

        new PluginInstruction(
            Title: "YAML Config Errors",
            Content: """
                If JobFunnel fails to start with a config error:

                1. **Validate YAML syntax** — YAML is whitespace-sensitive. Use a linter:
                   ```bash
                   python -c "import yaml; yaml.safe_load(open('search_config.yaml'))"
                   ```
                   A successful parse prints nothing. A syntax error shows the line number.

                2. **Check required fields** — `master_csv_file`, `search_terms[].keywords`,
                   and `search_terms[].providers` are required. Missing any will cause an error.

                3. **Provider name case** — use lowercase: `indeed`, `linkedin`, `glassdoor`.
                   Uppercase or mixed case may not be recognized.

                4. **File path** — on Windows, use forward slashes or escape backslashes:
                   ```yaml
                   master_csv_file: "C:/Users/you/jobs.csv"  # OK
                   master_csv_file: "C:\\Users\\you\\jobs.csv"  # Also OK
                   ```
                   Unescaped backslashes in YAML can cause unexpected parsing behavior.
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 2),

        new PluginInstruction(
            Title: "Provider-Specific Issues",
            Content: """
                **Indeed:** As of late 2023/2024, Indeed has deployed Cloudflare protection
                that aggressively blocks non-browser HTTP clients. If Indeed returns zero results:
                - Check the [JobFunnel issues tracker](https://github.com/PaulMcInnis/JobFunnel/issues)
                  for the current status — the maintainer posts workarounds when available
                - Consider removing `indeed` from providers temporarily and using
                  `linkedin` and `glassdoor` while a fix is developed

                **LinkedIn:** Public job listings are generally accessible without authentication.
                If you see errors related to login, check that you are not accidentally passing
                credentials — public scraping does not require them.

                **Glassdoor:** Requires a `city` and `country` in the config. Omitting location
                for Glassdoor typically returns no results rather than a global search.
                Add `city` and `country` to the relevant `search_terms` block to fix this.
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 3)
    ];

    public static List<PluginInstruction> GetApiInstructions() =>
    [
        new PluginInstruction(
            Title: "GitHub Repository",
            Content: """
                The JobFunnel source code is hosted at:

                **https://github.com/PaulMcInnis/JobFunnel**

                - **Author:** PaulMcInnis
                - **License:** MIT
                - **Stars:** ~2,125
                - **Language:** Python

                Visit the repository for:
                - Full README with installation and configuration instructions
                - Issue tracker — especially useful for provider-specific blocking workarounds
                - `YAML` config schema documentation
                - Contributing guidelines and open feature requests
                """,
            Category: InstructionCategory.Api,
            Order: 1),

        new PluginInstruction(
            Title: "Integration Status",
            Content: """
                **Current status: Documentation only — full integration coming soon.**

                This plugin currently provides:
                - Automatic git clone to `~/.jobfunnel-repo`
                - Automatic `pip install -e .` after clone/pull
                - Documentation and setup instructions (this page)
                - Status endpoint: `GET /api/jobfunnel/status`

                **Not yet available:**
                - Triggering JobFunnel searches via ToolGateway API
                - YAML config management through ToolGateway settings
                - CSV result streaming or import into the ToolGateway job pipeline
                - Scheduled/automated daily search runs managed by the gateway

                To use JobFunnel now, create a YAML config file and run it manually from the
                command line as described in the Setup and Usage sections above.
                """,
            Category: InstructionCategory.Api,
            Order: 2)
    ];
}
