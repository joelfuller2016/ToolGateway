using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.LinkedInEasyApply.Instructions;

/// <summary>
/// Provides documentation instructions for the LinkedIn Easy Apply Bot plugin covering setup,
/// usage, configuration, troubleshooting, and API reference.
/// </summary>
public static class LinkedInEasyApplyInstructions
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
                Before using the LinkedIn Easy Apply Bot, ensure the following are installed:

                - **Python 3.10 or later** — download from https://www.python.org/downloads/
                  Verify with: `python --version`
                - **Google Chrome** — the bot drives Chrome via Selenium. Download from
                  https://www.google.com/chrome/. Keep Chrome up to date.
                - **LinkedIn account** — a Premium account is recommended. The Easy Apply feature
                  is required on job listings for the bot to work; regular "Apply" buttons redirect
                  to external sites and are not automated.
                - **Git** — required for ToolGateway to auto-clone the repository.

                Note: Using automation on LinkedIn may violate their Terms of Service.
                Use a dedicated account and apply responsibly.
                """,
            Category: InstructionCategory.Setup,
            Order: 1),

        new PluginInstruction(
            Title: "Python Dependencies",
            Content: """
                ToolGateway automatically runs `pip install -r requirements.txt` after cloning.

                Key dependencies installed:
                - **selenium** — browser automation framework
                - **webdriver-manager** — automatically downloads the matching ChromeDriver version
                - **pyyaml** — parses the YAML configuration file

                To install manually:

                ```bash
                cd ~/.linkedin-easy-apply-repo
                pip install -r requirements.txt
                ```

                Verify the install:
                ```bash
                python -c "import selenium, yaml; print('OK')"
                ```
                """,
            Category: InstructionCategory.Setup,
            Order: 2),

        new PluginInstruction(
            Title: "Configuration Files",
            Content: """
                The bot requires two configuration files in the cloned repo directory:

                **1. config.py** — credentials, search terms, and behavioral settings.
                Copy the example from the repo:
                ```bash
                cp config.py.example config.py   # or copy manually on Windows
                ```

                Edit `config.py` with your LinkedIn credentials and job preferences.

                **2. additionalQuestions.yaml** — pre-filled answers for common application
                form questions (years of experience, work authorization, etc.).
                Copy the example:
                ```bash
                cp additionalQuestions.yaml.example additionalQuestions.yaml
                ```

                Fill in your answers before running the bot to avoid interactive prompts
                during application submission.
                """,
            Category: InstructionCategory.Setup,
            Order: 3),

        new PluginInstruction(
            Title: "Chrome WebDriver Setup",
            Content: """
                The bot uses `webdriver-manager` to automatically download ChromeDriver.
                No manual ChromeDriver installation is needed in most cases.

                **Verify it works:**
                ```bash
                cd ~/.linkedin-easy-apply-repo
                python -c "from webdriver_manager.chrome import ChromeDriverManager; print(ChromeDriverManager().install())"
                ```

                **If auto-download fails:**
                1. Identify your Chrome version: Settings > Help > About Google Chrome
                2. Download the matching ChromeDriver from https://chromedriver.chromium.org/downloads
                3. Place it in the repo directory or add it to your system PATH
                4. Update `config.py` to set the explicit ChromeDriver path if required

                On corporate networks, proxy settings may block the auto-download. In that case,
                download ChromeDriver manually and place it in the repo directory.
                """,
            Category: InstructionCategory.Setup,
            Order: 4)
    ];

    public static List<PluginInstruction> GetUsageInstructions() =>
    [
        new PluginInstruction(
            Title: "How It Works",
            Content: """
                The LinkedIn Easy Apply Bot uses Selenium to automate Chrome. When started, it:

                1. Opens Chrome and navigates to LinkedIn
                2. Logs in with your configured credentials
                3. Performs a job search using your configured keywords, location, and filters
                4. Iterates over job listings that have the **Easy Apply** button
                5. Clicks Easy Apply, fills in the multi-page application form using your
                   pre-configured answers from `additionalQuestions.yaml`
                6. Submits each application and logs the result

                Jobs that require an external application or where form fields cannot be
                auto-filled are skipped or paused for manual completion (configurable).

                > **Note:** This is a documentation and auto-update plugin. ToolGateway clones
                > the repo to `~/.linkedin-easy-apply-repo` for reference and auto-updates.
                > The bot must be run manually — ToolGateway does not start or manage it.
                """,
            Category: InstructionCategory.Usage,
            Order: 1),

        new PluginInstruction(
            Title: "Configuration Options",
            Content: """
                Key settings in `config.py` that control bot behavior:

                | Option | Description |
                |--------|-------------|
                | `username` | LinkedIn email address |
                | `password` | LinkedIn password |
                | `keywords` | Job title keywords to search (e.g., `["software engineer", "backend"]`) |
                | `location` | Search location (e.g., `"San Francisco, CA"`) |
                | `experienceLevels` | Filter by level: Entry, Mid-Senior, Director, etc. |
                | `jobTypes` | Full-time, Part-time, Contract, Internship |
                | `remote` | Filter: On-site, Remote, Hybrid |
                | `blacklistCompanies` | List of companies to skip entirely |
                | `blacklistTitles` | Job title substrings to skip |
                | `followCompanies` | Whether to follow companies after applying |

                These let you target your application campaign precisely and avoid
                wasting applications on irrelevant listings.
                """,
            Category: InstructionCategory.Usage,
            Order: 2),

        new PluginInstruction(
            Title: "Running the Bot",
            Content: """
                After configuring `config.py` and `additionalQuestions.yaml`, run the bot:

                ```bash
                cd ~/.linkedin-easy-apply-repo
                python linkedin.py
                ```

                The Chrome browser will open and you can watch the bot navigate LinkedIn.
                A log file is written to the repo directory tracking applications submitted,
                skipped, and any errors encountered.

                **Recommended first run:**
                1. Set a low `maxApplications` (e.g., 5) to test behavior
                2. Watch the first few applications to verify form-filling is correct
                3. Increase the limit once you are confident in the configuration
                """,
            Category: InstructionCategory.Usage,
            Order: 3),

        new PluginInstruction(
            Title: "Dry Run Mode",
            Content: """
                Use dry run mode to test your configuration without actually submitting applications:

                In `config.py`, set:
                ```python
                dryRun = True
                ```

                In dry run mode, the bot:
                - Navigates LinkedIn and finds Easy Apply jobs as normal
                - Fills in all form fields
                - **Does not** click the final "Submit" button
                - Logs what it would have submitted

                This lets you verify that your `additionalQuestions.yaml` answers map correctly
                to application form fields before committing to real applications.

                Always do a dry run after updating `additionalQuestions.yaml` or when testing
                a new job search configuration.
                """,
            Category: InstructionCategory.Usage,
            Order: 4)
    ];

    public static List<PluginInstruction> GetConfigurationInstructions() =>
    [
        new PluginInstruction(
            Title: "config.py Reference",
            Content: """
                Full reference for the main configuration file:

                ```python
                # Credentials
                username = "your.email@example.com"
                password = "yourpassword"

                # Search parameters
                keywords = ["software engineer", "backend developer"]
                location = "San Francisco, CA"

                # Filters (set to [] to include all)
                experienceLevels = ["Mid-Senior level", "Entry level"]
                jobTypes = ["Full-time"]
                remote = ["Remote", "Hybrid"]

                # Blacklists
                blacklistCompanies = ["CompanyToSkip", "AnotherCompany"]
                blacklistTitles = ["senior staff", "principal"]

                # Behavior
                dryRun = False           # True = don't submit, just log
                maxApplications = 50     # Max applications per run (0 = unlimited)
                headless = False         # True = run Chrome in headless mode
                followCompanies = False  # Follow company pages after applying

                # Delays (seconds) — increase to reduce rate limiting risk
                minDelay = 3
                maxDelay = 7
                ```
                """,
            Category: InstructionCategory.Configuration,
            Order: 1),

        new PluginInstruction(
            Title: "additionalQuestions.yaml Reference",
            Content: """
                Pre-filled answers for common application form questions.
                The bot matches form labels to keys in this file.

                ```yaml
                # Work authorization
                "Are you legally authorized to work in the United States?": "Yes"
                "Will you now or in the future require sponsorship?": "No"

                # Experience (years)
                "Years of experience with Python": "5"
                "Years of experience with JavaScript": "3"

                # Education
                "Highest level of education": "Bachelor's Degree"

                # General
                "Cover letter": ""   # Leave blank to skip or provide a default
                "LinkedIn profile URL": "https://linkedin.com/in/yourprofile"
                "Website / Portfolio": "https://yourportfolio.com"
                "Phone number": "+1-555-555-5555"
                ```

                Keys are matched case-insensitively against form field labels. Add entries
                for any questions you encounter during manual application reviews.
                """,
            Category: InstructionCategory.Configuration,
            Order: 2),

        new PluginInstruction(
            Title: "Advanced Options",
            Content: """
                **Headless mode** — run Chrome without a visible window:
                ```python
                headless = True
                ```
                Useful for running on a server or in the background. Note that some
                anti-bot systems detect headless Chrome more aggressively.

                **Application limits** — prevent over-applying in a single session:
                ```python
                maxApplications = 25   # Stop after 25 successful submissions
                ```

                **Delay tuning** — mimic human browsing patterns:
                ```python
                minDelay = 5    # Minimum seconds between actions
                maxDelay = 12   # Maximum seconds between actions
                ```
                Longer delays reduce the risk of triggering LinkedIn's rate limiting
                and anti-automation detection.

                **ChromeDriver path** — if auto-detection fails:
                ```python
                chromeDriverPath = "C:/path/to/chromedriver.exe"
                ```
                """,
            Category: InstructionCategory.Configuration,
            Order: 3)
    ];

    public static List<PluginInstruction> GetTroubleshootingInstructions() =>
    [
        new PluginInstruction(
            Title: "ChromeDriver Version Mismatch",
            Content: """
                **Error:** `SessionNotCreatedException: This version of ChromeDriver only supports Chrome version X`

                **Fix:**
                1. Check your Chrome version: Chrome menu > Help > About Google Chrome
                2. `webdriver-manager` should auto-match, but may be caching an old version
                3. Clear the webdriver-manager cache:
                   ```bash
                   # Windows
                   rmdir /s /q "%USERPROFILE%\.wdm"
                   # Linux/macOS
                   rm -rf ~/.wdm
                   ```
                4. Rerun `pip install --upgrade webdriver-manager` to get the latest version
                5. If Chrome auto-updates frequently, pin Chrome to a specific version or
                   use Chrome for Testing: https://googlechromelabs.github.io/chrome-for-testing/
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 1),

        new PluginInstruction(
            Title: "LinkedIn Login Issues and CAPTCHA",
            Content: """
                If the bot fails to log in or encounters a CAPTCHA:

                1. **Verify credentials** in `config.py` match what you use to log in manually
                2. **Complete any pending LinkedIn verification** by logging in via a browser first —
                   LinkedIn may require email or phone verification after detecting automation
                3. **CAPTCHA challenges** cannot be solved automatically — if encountered, the bot
                   will typically pause or fail. Options:
                   - Solve the CAPTCHA manually in the open Chrome window (if not headless)
                   - Use a CAPTCHA-solving service (advanced, not built-in)
                   - Reduce automation frequency to reduce CAPTCHA triggering
                4. **2FA / Two-step verification** — disable 2FA on the automation account or use
                   a trusted device so LinkedIn does not prompt for 2FA during automated login
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 2),

        new PluginInstruction(
            Title: "Rate Limiting",
            Content: """
                LinkedIn limits automated activity. Signs of rate limiting include:

                - Slow page loads or timeouts during scraping
                - "Hmm, that's odd" or "Something went wrong" pages
                - Sudden redirects to the login page mid-session
                - Account temporarily restricted from searching

                **Recommended delays:** Set `minDelay = 5` and `maxDelay = 15` in config.py.

                **Best practices:**
                1. Do not run the bot for more than 1-2 hours continuously
                2. Apply to no more than 50-100 jobs per day
                3. Run the bot during normal business hours to blend with human traffic
                4. Add manual pauses between sessions (hours, not minutes)
                5. Monitor your LinkedIn account for any warning emails from LinkedIn
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 3),

        new PluginInstruction(
            Title: "DOM Changes Breaking Selectors",
            Content: """
                LinkedIn periodically updates their UI, which can break the bot's CSS/XPath selectors.

                **Symptoms:** The bot clicks wrong elements, skips applications unexpectedly,
                or throws `NoSuchElementException`.

                **Fixes:**
                1. Check the [repository issues](https://github.com/nicolomantini/LinkedIn-Easy-Apply-Bot/issues)
                   — the community usually reports and fixes selector changes quickly
                2. Pull the latest version of the repo (ToolGateway handles this via git pull)
                3. If the latest repo still has issues, inspect the broken element in Chrome DevTools
                   and update the selector in the relevant Python file
                4. Consider watching the repository for new releases: GitHub > Watch > Releases only
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 4)
    ];

    public static List<PluginInstruction> GetApiInstructions() =>
    [
        new PluginInstruction(
            Title: "GitHub Repository",
            Content: """
                The LinkedIn Easy Apply Bot source code is hosted at:

                **https://github.com/nicolomantini/LinkedIn-Easy-Apply-Bot**

                - **Author:** nicolomantini
                - **License:** Apache-2.0
                - **Stars:** ~1,111
                - **Language:** Python (Selenium)

                Visit the repository for:
                - Full README with setup instructions and screenshots
                - Issue tracker for bug reports and selector fix updates
                - `config.py.example` and `additionalQuestions.yaml.example` templates
                - Community-contributed tips for avoiding detection
                """,
            Category: InstructionCategory.Api,
            Order: 1),

        new PluginInstruction(
            Title: "Integration Status",
            Content: """
                **Current status: Documentation only — full integration coming soon.**

                This plugin currently provides:
                - Automatic git clone to `~/.linkedin-easy-apply-repo`
                - Automatic `pip install -r requirements.txt` after clone/pull
                - Documentation and setup instructions (this page)
                - Status endpoint: `GET /api/linkedin-easy-apply/status`

                **Not yet available:**
                - Starting/stopping the bot via ToolGateway API
                - Configuring `config.py` through ToolGateway settings
                - Run history, application counts, or log streaming through the gateway
                - Integration with the ToolGateway job pipeline

                To use the bot now, configure and run it manually from the cloned repo
                as described in the Setup and Usage sections above.
                """,
            Category: InstructionCategory.Api,
            Order: 2)
    ];
}
