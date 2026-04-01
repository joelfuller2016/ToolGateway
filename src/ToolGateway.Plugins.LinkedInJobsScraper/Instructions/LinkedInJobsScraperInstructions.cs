using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.LinkedInJobsScraper.Instructions;

/// <summary>
/// Provides documentation instructions for the LinkedIn Jobs Scraper plugin covering setup, usage,
/// configuration, troubleshooting, and API reference.
/// </summary>
public static class LinkedInJobsScraperInstructions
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
                py-linkedin-jobs-scraper requires Python 3.8 or later and Chromium installed via Playwright.

                1. Download Python from https://www.python.org/downloads/
                2. Verify: `python --version` (must be 3.8+)
                3. Install Playwright's Python package: `pip install playwright`
                4. Install Chromium browser: `python -m playwright install chromium`

                On Windows, you may need to use `py` instead of `python`.
                Chromium is downloaded automatically by Playwright — no manual browser install needed.
                """,
            Category: InstructionCategory.Setup,
            Order: 1),

        new PluginInstruction(
            Title: "Installation",
            Content: """
                ToolGateway handles the initial repository setup when the plugin is enabled:

                1. The repository is auto-cloned to `~/.linkedin-jobs-scraper-repo` (configurable via `LocalPath`)
                2. `pip install -e .` runs automatically after cloning inside a virtual environment

                For isolated use, create a dedicated virtual environment first:

                ```bash
                git clone https://github.com/spinlud/py-linkedin-jobs-scraper.git ~/.linkedin-jobs-scraper-repo
                cd ~/.linkedin-jobs-scraper-repo
                python -m venv .venv
                .venv\Scripts\activate      # Windows
                # source .venv/bin/activate  # Linux/Mac
                pip install -e .
                ```
                """,
            Category: InstructionCategory.Setup,
            Order: 2),

        new PluginInstruction(
            Title: "Playwright Browser Install",
            Content: """
                After installing the Python package, install the Chromium browser that Playwright
                will use for headless scraping:

                ```bash
                python -m playwright install chromium
                ```

                This downloads a pinned Chromium build (~150 MB) to a Playwright-managed directory.
                You only need to run this once per machine (or after upgrading Playwright).

                To verify Chromium is available:
                ```bash
                python -m playwright chromium --version
                ```

                On Windows, if you see a "playwright not found" error, ensure your virtual
                environment is activated and try `py -m playwright install chromium`.
                """,
            Category: InstructionCategory.Setup,
            Order: 3)
    ];

    public static List<PluginInstruction> GetUsageInstructions() =>
    [
        new PluginInstruction(
            Title: "How It Works",
            Content: """
                py-linkedin-jobs-scraper uses headless Chromium to browse LinkedIn job listings
                exactly as a human user would. As each job listing is found and parsed,
                the scraper fires a `DATA` event with the structured job details.

                The event-driven architecture means you receive jobs in real time as they are
                scraped — no waiting for the entire query to complete before processing.

                The scraper handles:
                - Pagination through multiple pages of results
                - Anti-bot detection avoidance via configurable slow_mo and randomized delays
                - Optional LinkedIn login for authenticated job listings
                - Parallel workers for faster multi-query scraping
                """,
            Category: InstructionCategory.Usage,
            Order: 1),

        new PluginInstruction(
            Title: "Event-Driven API",
            Content: """
                The library exposes three primary events you subscribe to:

                | Event | Trigger | Data |
                |---|---|---|
                | `Events.DATA` | A job is scraped | `EventData` object with full job details |
                | `Events.ERROR` | An error occurs | Exception message |
                | `Events.END` | All queries complete | None |

                `EventData` fields include: `title`, `company`, `company_link`, `date`,
                `link`, `insights`, `description`, `location`, `job_id`.

                Subscribe with `.on(event, callback)` before calling `.run()`.
                """,
            Category: InstructionCategory.Usage,
            Order: 2),

        new PluginInstruction(
            Title: "Search Parameters",
            Content: """
                Customize searches using `Query` and `QueryOptions`:

                | Parameter | Type | Description |
                |---|---|---|
                | `query` | str | Job title or keywords (e.g. "Software Engineer") |
                | `locations` | list[str] | List of locations (e.g. ["United States", "Remote"]) |
                | `job_type` | JobType | FULL_TIME, PART_TIME, CONTRACT, TEMPORARY, INTERNSHIP |
                | `experience_level` | ExperienceLevel | ENTRY_LEVEL, ASSOCIATE, MID_SENIOR, DIRECTOR |
                | `date_posted` | DatePosted | ANY, PAST_MONTH, PAST_WEEK, PAST_24_HOURS |
                | `remote` | RelevanceFilterValues | REMOTE, ON_SITE, HYBRID |
                | `limit` | int | Maximum jobs to return per query |

                Import enums from `linkedin_jobs_scraper.query`.
                """,
            Category: InstructionCategory.Usage,
            Order: 3),

        new PluginInstruction(
            Title: "Slow Login Support",
            Content: """
                LinkedIn may present login challenges or CAPTCHA prompts for automated traffic.
                py-linkedin-jobs-scraper supports a "slow login" mode for handling these:

                1. Run with `headless=False` to see the browser window
                2. Manually log in to LinkedIn when the browser opens
                3. After login, the scraper proceeds automatically

                For unattended scraping, use `slow_mo` and `max_workers=1` to reduce detection:

                ```python
                scraper = LinkedinScraper(
                    headless=True,
                    slow_mo=0.5,      # 0.5 seconds between actions
                    max_workers=1,    # single worker reduces bot signals
                    page_load_timeout=40
                )
                ```
                """,
            Category: InstructionCategory.Usage,
            Order: 4),

        new PluginInstruction(
            Title: "Example Python Code",
            Content: """
                Complete working example:

                ```python
                from linkedin_jobs_scraper import LinkedinScraper
                from linkedin_jobs_scraper.events import Events, EventData
                from linkedin_jobs_scraper.query import Query, QueryOptions, QueryFilters
                from linkedin_jobs_scraper.query import JobType, ExperienceLevel, DatePosted

                def on_data(data: EventData):
                    print(f"[{data.date}] {data.title} at {data.company} — {data.location}")
                    print(f"  Link: {data.link}")

                def on_error(error):
                    print(f"[ERROR] {error}")

                def on_end():
                    print("Scraping complete.")

                scraper = LinkedinScraper(headless=True, max_workers=1, slow_mo=0.5)

                scraper.on(Events.DATA, on_data)
                scraper.on(Events.ERROR, on_error)
                scraper.on(Events.END, on_end)

                scraper.run([
                    Query(
                        query='Software Engineer',
                        options=QueryOptions(
                            locations=['United States'],
                            filters=QueryFilters(
                                job_type=[JobType.FULL_TIME],
                                experience=[ExperienceLevel.MID_SENIOR],
                                date_posted=DatePosted.PAST_WEEK,
                            ),
                            limit=50,
                        )
                    )
                ])
                ```
                """,
            Category: InstructionCategory.Usage,
            Order: 5)
    ];

    public static List<PluginInstruction> GetConfigurationInstructions() =>
    [
        new PluginInstruction(
            Title: "Scraper Options",
            Content: """
                `LinkedinScraper` constructor parameters control browser behavior:

                | Option | Type | Default | Description |
                |---|---|---|---|
                | `headless` | bool | True | Run Chromium without a visible window |
                | `slow_mo` | float | 0 | Seconds to wait between browser actions (reduces detection) |
                | `max_workers` | int | 1 | Number of parallel browser workers |
                | `page_load_timeout` | int | 40 | Seconds before a page load times out |
                | `chrome_executable_path` | str | None | Override Playwright's Chromium with a custom binary |

                Recommended production settings for reduced bot detection:
                ```python
                LinkedinScraper(headless=True, slow_mo=0.5, max_workers=1, page_load_timeout=60)
                ```
                """,
            Category: InstructionCategory.Configuration,
            Order: 1),

        new PluginInstruction(
            Title: "Query Options",
            Content: """
                `QueryOptions` controls what is fetched per query:

                | Option | Type | Description |
                |---|---|---|
                | `locations` | list[str] | Geographic locations to search |
                | `limit` | int | Max jobs to fetch for this query (default: 25) |
                | `filters` | QueryFilters | Job type, experience, date posted, remote filters |
                | `optimize` | bool | Skip description fetching for faster results (default: False) |

                When `optimize=True`, the `description` field will be empty but scraping
                is significantly faster — useful when you only need titles and links.
                """,
            Category: InstructionCategory.Configuration,
            Order: 2),

        new PluginInstruction(
            Title: "Chrome/Chromium Path Override",
            Content: """
                By default, Playwright manages its own Chromium installation. To use a system
                Chrome or a custom Chromium binary:

                ```python
                scraper = LinkedinScraper(
                    headless=True,
                    chrome_executable_path='/usr/bin/google-chrome'
                    # Windows: chrome_executable_path='C:/Program Files/Google/Chrome/Application/chrome.exe'
                )
                ```

                Only use this override if Playwright's built-in Chromium has issues on your system.
                Playwright's managed browser is generally more stable for automated scraping.
                """,
            Category: InstructionCategory.Configuration,
            Order: 3)
    ];

    public static List<PluginInstruction> GetTroubleshootingInstructions() =>
    [
        new PluginInstruction(
            Title: "Chromium Not Found",
            Content: """
                If you see "BrowserType.launch: Executable doesn't exist" or similar:

                1. Run the Playwright browser install: `python -m playwright install chromium`
                2. Verify installation: `python -m playwright chromium --version`
                3. If using a virtual environment, ensure it is activated before installing
                4. On Linux, install Playwright system dependencies:
                   ```bash
                   python -m playwright install-deps chromium
                   ```
                5. Check that `PLAYWRIGHT_BROWSERS_PATH` is not set to an invalid path
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 1),

        new PluginInstruction(
            Title: "LinkedIn Rate Limiting",
            Content: """
                LinkedIn aggressively rate-limits and blocks automated access. Mitigation strategies:

                1. Use `slow_mo=0.5` or higher to slow browser actions
                2. Set `max_workers=1` to avoid parallel requests from the same IP
                3. Keep `limit` per query small (25-50) rather than scraping hundreds at once
                4. Add delays between runs — avoid scraping continuously
                5. If blocked, wait 30-60 minutes before retrying
                6. Do not use proxies that LinkedIn has already flagged

                Signs of rate limiting: empty results, redirect to login page, or CAPTCHA prompts
                even in headless mode.
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 2),

        new PluginInstruction(
            Title: "Login Challenges",
            Content: """
                LinkedIn may require login or show security challenges:

                1. Run with `headless=False` to see the browser and manually complete the challenge
                2. After logging in successfully once, Playwright may preserve the session in its
                   user data directory for subsequent runs
                3. If using a dedicated LinkedIn account for scraping, keep it active to avoid
                   account restrictions
                4. Security verification (email/phone code) must be completed manually
                5. Consider using LinkedIn's official Jobs API for production use cases that
                   require high reliability
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 3),

        new PluginInstruction(
            Title: "Playwright Installation Issues on Windows",
            Content: """
                Common Playwright issues on Windows:

                1. **Visual C++ Redistributable missing:** Install from Microsoft if Chromium crashes on launch
                2. **Windows Defender blocking:** Add the Playwright browsers directory to exclusions
                   (`%USERPROFILE%\AppData\Local\ms-playwright`)
                3. **Long path issues:** Enable long path support in Windows or use a shorter `LocalPath`
                4. **Antivirus interference:** Some AV software blocks headless browsers — whitelist
                   the Playwright Chromium executable if needed
                5. **PowerShell execution policy:** Run `Set-ExecutionPolicy RemoteSigned` if pip scripts fail

                Run `python -m playwright install --with-deps chromium` to install system dependencies
                automatically on supported platforms.
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 4)
    ];

    public static List<PluginInstruction> GetApiInstructions() =>
    [
        new PluginInstruction(
            Title: "GitHub Repository",
            Content: """
                py-linkedin-jobs-scraper is an open-source project maintained by spinlud.

                **Repository:** [https://github.com/spinlud/py-linkedin-jobs-scraper](https://github.com/spinlud/py-linkedin-jobs-scraper)

                - License: MIT
                - Stars: 468+
                - Language: Python (Playwright, Chromium)
                - Issues: https://github.com/spinlud/py-linkedin-jobs-scraper/issues
                - PyPI package: `pip install linkedin-jobs-scraper`

                A Node.js version is also available at:
                https://github.com/spinlud/linkedin-jobs-scraper
                """,
            Category: InstructionCategory.Api,
            Order: 1),

        new PluginInstruction(
            Title: "Integration Status",
            Content: """
                This plugin is **documentation-only**. ToolGateway provides:

                - Automatic repository cloning to `~/.linkedin-jobs-scraper-repo`
                - `pip install -e .` execution after clone
                - Git pull updates via the standard plugin update mechanism
                - Status reporting via `GET /api/linkedin-jobs-scraper/status`

                py-linkedin-jobs-scraper is used as a **Python library independently**.
                There is no HTTP proxy or API bridge — you import and run it directly in Python scripts.

                For quick install without cloning:
                ```bash
                pip install linkedin-jobs-scraper
                python -m playwright install chromium
                ```
                """,
            Category: InstructionCategory.Api,
            Order: 2)
    ];
}
