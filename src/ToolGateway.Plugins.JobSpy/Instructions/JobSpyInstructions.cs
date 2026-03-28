using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobSpy.Instructions;

/// <summary>
/// Provides documentation instructions for the JobSpy plugin covering setup, usage,
/// configuration, troubleshooting, and API reference.
/// </summary>
public static class JobSpyInstructions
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
            Title: "Install Python",
            Content: """
                JobSpy requires Python 3.10 or later.

                1. Download from https://www.python.org/downloads/
                2. Install with "Add to PATH" checked
                3. Verify: `python --version`

                On Windows, you may need to use `py` instead of `python`.
                """,
            Category: InstructionCategory.Setup,
            Order: 1),

        new PluginInstruction(
            Title: "Automatic Setup",
            Content: """
                The plugin automatically handles setup when enabled:

                1. Detects Python on PATH (or uses configured PythonPath)
                2. Clones the JobSpy repo to ~/.jobspy-repo
                3. Creates a Python virtual environment (.venv)
                4. Installs JobSpy + FastAPI + uvicorn via pip
                5. Starts the daemon on the configured port

                No manual setup is required if Python and git are available.
                """,
            Category: InstructionCategory.Setup,
            Order: 2),

        new PluginInstruction(
            Title: "Manual Setup",
            Content: """
                If automatic setup fails, install manually:

                ```bash
                git clone https://github.com/speedyapply/JobSpy.git ~/.jobspy-repo
                cd ~/.jobspy-repo
                python -m venv .venv
                .venv/Scripts/activate     # Windows
                # source .venv/bin/activate # Linux/Mac
                pip install -e . uvicorn fastapi
                ```

                Then restart the ToolGateway server.
                """,
            Category: InstructionCategory.Setup,
            Order: 3)
    ];

    public static List<PluginInstruction> GetUsageInstructions() =>
    [
        new PluginInstruction(
            Title: "Scraping Jobs",
            Content: """
                Send a POST request to `/api/jobspy/scrape` with a JSON body:

                ```bash
                curl -X POST http://localhost:5000/api/jobspy/scrape \
                  -H "Content-Type: application/json" \
                  -d '{
                    "searchTerm": "software engineer",
                    "location": "San Francisco, CA",
                    "siteName": "indeed,linkedin",
                    "resultsWanted": 10,
                    "country": "USA"
                  }'
                ```

                The response includes a `jobs` array, `totalResults` count, and `elapsedSeconds`.
                """,
            Category: InstructionCategory.Usage,
            Order: 1),

        new PluginInstruction(
            Title: "Supported Sites",
            Content: """
                Query the supported sites:

                ```bash
                curl http://localhost:5000/api/jobspy/sites
                ```

                Currently supported: Indeed, LinkedIn, ZipRecruiter, Glassdoor,
                Google Jobs, Bayt, Naukri, and Workday.
                """,
            Category: InstructionCategory.Usage,
            Order: 2),

        new PluginInstruction(
            Title: "Filtering Results",
            Content: """
                Use request parameters to narrow results:

                - `isRemote: true` - remote-only positions
                - `jobType: "fulltime"` - fulltime, parttime, contract, internship
                - `hoursOld: 24` - only jobs posted in the last 24 hours
                - `offset: 20` - skip first 20 results (pagination)

                Example:

                ```bash
                curl -X POST http://localhost:5000/api/jobspy/scrape \
                  -H "Content-Type: application/json" \
                  -d '{
                    "searchTerm": "data scientist",
                    "isRemote": true,
                    "hoursOld": 48,
                    "resultsWanted": 50
                  }'
                ```
                """,
            Category: InstructionCategory.Usage,
            Order: 3)
    ];

    public static List<PluginInstruction> GetConfigurationInstructions() =>
    [
        new PluginInstruction(
            Title: "Configuration Reference",
            Content: """
                All settings under the `JobSpy` section in appsettings.json:

                ```json
                {
                  "JobSpy": {
                    "Enabled": true,
                    "DaemonPort": 8765,
                    "DaemonAutoStart": true,
                    "TimeoutSeconds": 120,
                    "PythonPath": null,
                    "ProxyUrl": null,
                    "UseVenv": true,
                    "LocalPath": "~/.jobspy-repo",
                    "RepositoryUrl": "https://github.com/speedyapply/JobSpy.git"
                  }
                }
                ```
                """,
            Category: InstructionCategory.Configuration,
            Order: 1),

        new PluginInstruction(
            Title: "Proxy Configuration",
            Content: """
                To use a proxy for scraping (helps avoid rate limiting):

                ```json
                {
                  "JobSpy": {
                    "ProxyUrl": "http://user:pass@proxy.example.com:8080"
                  }
                }
                ```

                The proxy can also be overridden per-request using the `proxyUrl` field
                in the scrape request body.
                """,
            Category: InstructionCategory.Configuration,
            Order: 2),

        new PluginInstruction(
            Title: "Python Path",
            Content: """
                If Python is not on your PATH, specify its location explicitly:

                ```json
                {
                  "JobSpy": {
                    "PythonPath": "C:/Python312/python.exe"
                  }
                }
                ```

                When null, the plugin auto-detects Python from the system PATH.
                """,
            Category: InstructionCategory.Configuration,
            Order: 3),

        new PluginInstruction(
            Title: "Virtual Environment",
            Content: """
                By default, the plugin creates a Python venv at `{LocalPath}/.venv`.
                Disable this if you prefer a system-wide install:

                ```json
                {
                  "JobSpy": {
                    "UseVenv": false
                  }
                }
                ```

                When UseVenv is true (default), all pip installs target the venv.
                """,
            Category: InstructionCategory.Configuration,
            Order: 4)
    ];

    public static List<PluginInstruction> GetTroubleshootingInstructions() =>
    [
        new PluginInstruction(
            Title: "Python Not Found",
            Content: """
                If the plugin reports Python is not found:

                1. Verify Python is installed: `python --version` or `py --version`
                2. Ensure Python is on your system PATH
                3. Set `PythonPath` explicitly in configuration
                4. On Windows, try using the full path: `C:\Python312\python.exe`
                5. Check that Python 3.10+ is installed (older versions are not supported)
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 1),

        new PluginInstruction(
            Title: "Venv Creation Fails",
            Content: """
                If virtual environment creation fails:

                1. Ensure `python -m venv` works from the command line
                2. On Debian/Ubuntu, install: `sudo apt install python3-venv`
                3. Delete the `.venv` directory and let the plugin recreate it
                4. Try creating it manually:
                   ```bash
                   cd ~/.jobspy-repo
                   python -m venv .venv
                   ```
                5. Set `UseVenv: false` as a workaround
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 2),

        new PluginInstruction(
            Title: "Daemon Not Starting",
            Content: """
                If the daemon fails to start:

                1. Check the status endpoint: `GET /api/jobspy/status`
                2. Verify the port is not in use: `netstat -ano | findstr 8765`
                3. Check Python can import JobSpy:
                   ```bash
                   .venv/Scripts/python -c "from jobspy import scrape_jobs; print('ok')"
                   ```
                4. Ensure FastAPI and uvicorn are installed in the venv
                5. Try running the daemon manually:
                   ```bash
                   .venv/Scripts/python Scripts/jobspy_server.py --port 8765
                   ```
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 3),

        new PluginInstruction(
            Title: "Scrape Returning Empty Results",
            Content: """
                If scrapes return zero jobs:

                1. Verify the search term is not too specific
                2. Try different sites: some sites block automated access
                3. Use a proxy to avoid IP-based rate limiting
                4. Increase `hoursOld` to widen the time window
                5. Check if the site is accessible from your network
                6. Review daemon logs for scraping errors
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 4)
    ];

    public static List<PluginInstruction> GetApiInstructions() =>
    [
        new PluginInstruction(
            Title: "POST /api/jobspy/scrape",
            Content: """
                Scrapes job listings from configured sites.

                **Request Body:**
                ```json
                {
                  "searchTerm": "string (required)",
                  "location": "string | null",
                  "siteName": "string | null (csv: indeed,linkedin)",
                  "resultsWanted": 20,
                  "country": "USA",
                  "isRemote": "bool | null",
                  "jobType": "string | null (fulltime|parttime|contract|internship)",
                  "hoursOld": "int | null",
                  "proxyUrl": "string | null",
                  "offset": 0
                }
                ```

                **Response (200):**
                ```json
                {
                  "jobs": [...],
                  "totalResults": 15,
                  "error": null,
                  "elapsedSeconds": 4.2
                }
                ```

                **Response (422):** Returns error field with failure reason.
                """,
            Category: InstructionCategory.Api,
            Order: 1),

        new PluginInstruction(
            Title: "GET /api/jobspy/sites",
            Content: """
                Returns the list of supported job sites.

                ```bash
                curl http://localhost:5000/api/jobspy/sites
                ```

                **Response:**
                ```json
                {
                  "sites": ["indeed", "linkedin", "zip_recruiter", "glassdoor", "google", "bayt", "naukri", "workday"]
                }
                ```
                """,
            Category: InstructionCategory.Api,
            Order: 2),

        new PluginInstruction(
            Title: "GET /api/jobspy/status",
            Content: """
                Returns daemon and installation status.

                ```bash
                curl http://localhost:5000/api/jobspy/status
                ```

                **Response:**
                ```json
                {
                  "isRunning": true,
                  "port": 8765,
                  "processId": 12345,
                  "pythonVersion": "Python 3.12.0",
                  "jobSpyVersion": "1.1.70",
                  "installed": true,
                  "installError": null
                }
                ```
                """,
            Category: InstructionCategory.Api,
            Order: 3),

        new PluginInstruction(
            Title: "POST /api/jobspy/update, /restart, /install",
            Content: """
                **POST /api/jobspy/update** - Runs git pull + pip install to update JobSpy.

                ```bash
                curl -X POST http://localhost:5000/api/jobspy/update
                ```

                **POST /api/jobspy/restart** - Restarts the daemon process.

                ```bash
                curl -X POST http://localhost:5000/api/jobspy/restart
                ```

                **POST /api/jobspy/install** - Reinstalls the Python environment from scratch.

                ```bash
                curl -X POST http://localhost:5000/api/jobspy/install
                ```
                """,
            Category: InstructionCategory.Api,
            Order: 4)
    ];
}
