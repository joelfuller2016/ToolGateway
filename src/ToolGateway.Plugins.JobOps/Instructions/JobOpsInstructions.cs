using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobOps.Instructions;

/// <summary>
/// Documentation instructions for the JobOps plugin covering setup, usage, configuration,
/// troubleshooting, and API reference.
/// </summary>
public static class JobOpsInstructions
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
        new PluginInstruction(
            Title: "Prerequisites",
            Content: """
                JobOps requires Docker to run. Ensure Docker Desktop (Windows/Mac)
                or the Docker daemon (Linux) is installed and running.

                1. Install Docker: https://docs.docker.com/get-docker/
                2. Verify: `docker info`
                3. The plugin will automatically pull and start the container.
                """,
            Category: InstructionCategory.Setup,
            Order: 1),

        new PluginInstruction(
            Title: "Automatic Setup",
            Content: """
                When enabled, the plugin automatically:

                1. Checks Docker availability
                2. Pulls the latest `ghcr.io/dakheera47/job-ops:latest` image
                3. Creates a data directory at ~/.jobops-data for persistence
                4. Starts the container with port mapping and volume mounts
                5. Polls the /health endpoint every 30 seconds
                6. Auto-restarts the container if it becomes unhealthy

                No manual Docker commands are needed.
                """,
            Category: InstructionCategory.Setup,
            Order: 2),

        new PluginInstruction(
            Title: "Initial Configuration",
            Content: """
                After first start, open the JobOps dashboard:

                http://localhost:3005

                The onboarding wizard will guide you through:
                1. Setting up an LLM provider (OpenRouter, Ollama, etc.)
                2. Uploading your resume for AI scoring
                3. Configuring search preferences
                4. Optional: Gmail OAuth for email tracking
                """,
            Category: InstructionCategory.Setup,
            Order: 3)
    ];

    public static List<PluginInstruction> GetUsageInstructions() =>
    [
        new PluginInstruction(
            Title: "Running a Pipeline",
            Content: """
                Start a full scrape + score + tailor pipeline:

                ```bash
                curl -X POST http://localhost:5234/api/jobops/pipeline/run \
                  -H "Content-Type: application/json" \
                  -d '{"searchTerms": ["software engineer"], "location": "Remote"}'
                ```

                The pipeline discovers jobs, scores them with AI (0-100),
                and generates tailored resume summaries for top matches.
                """,
            Category: InstructionCategory.Usage,
            Order: 1),

        new PluginInstruction(
            Title: "Browsing Jobs",
            Content: """
                List discovered jobs sorted by AI suitability score:

                ```bash
                curl "http://localhost:5234/api/jobops/jobs?sortBy=suitabilityScore&sortOrder=desc&limit=20"
                ```

                Filter by status: `discovered`, `processing`, `ready`, `applied`, `in_progress`, `skipped`.
                """,
            Category: InstructionCategory.Usage,
            Order: 2),

        new PluginInstruction(
            Title: "Email Tracking",
            Content: """
                After connecting Gmail via OAuth in the dashboard, trigger a sync:

                ```bash
                curl -X POST http://localhost:5234/api/jobops/email/sync
                ```

                Then check the tracking inbox:

                ```bash
                curl http://localhost:5234/api/jobops/email/inbox
                ```

                AI classifies emails as: interview, rejection, offer, follow-up.
                """,
            Category: InstructionCategory.Usage,
            Order: 3)
    ];

    public static List<PluginInstruction> GetConfigurationInstructions() =>
    [
        new PluginInstruction(
            Title: "Configuration Reference",
            Content: """
                All settings under the `JobOps` section in appsettings.json:

                ```json
                {
                  "JobOps": {
                    "Enabled": true,
                    "DockerImage": "ghcr.io/dakheera47/job-ops:latest",
                    "ContainerName": "jobops",
                    "HostPort": 3005,
                    "ContainerPort": 3001,
                    "ContainerAutoStart": true,
                    "PullOnStart": true,
                    "TimeoutSeconds": 120,
                    "DataDir": "~/.jobops-data",
                    "EnvFilePath": null,
                    "BasicAuthUser": null,
                    "BasicAuthPassword": null
                  }
                }
                ```
                """,
            Category: InstructionCategory.Configuration,
            Order: 1),

        new PluginInstruction(
            Title: "Environment File",
            Content: """
                Create a .env file for job-ops configuration:

                ```env
                MODEL=google/gemini-3-flash-preview
                RXRESUME_EMAIL=your@email.com
                RXRESUME_PASSWORD=your_password
                GMAIL_OAUTH_CLIENT_ID=...
                GMAIL_OAUTH_CLIENT_SECRET=...
                ```

                Point to it in the plugin config:
                ```json
                { "JobOps": { "EnvFilePath": "C:/Users/you/.jobops.env" } }
                ```
                """,
            Category: InstructionCategory.Configuration,
            Order: 2),

        new PluginInstruction(
            Title: "Basic Auth",
            Content: """
                To protect write endpoints with Basic Auth:

                ```json
                {
                  "JobOps": {
                    "BasicAuthUser": "admin",
                    "BasicAuthPassword": "secret"
                  }
                }
                ```

                The plugin passes these as environment variables to the container
                and uses them for all API requests from ToolGateway.
                """,
            Category: InstructionCategory.Configuration,
            Order: 3)
    ];

    public static List<PluginInstruction> GetTroubleshootingInstructions() =>
    [
        new PluginInstruction(
            Title: "Container Not Starting",
            Content: """
                If the container fails to start:

                1. Check Docker is running: `docker info`
                2. Check port availability: `netstat -ano | findstr 3005`
                3. Check container logs: `docker logs jobops`
                4. Try manual start:
                   ```bash
                   docker run -d --name jobops -p 3005:3001 \
                     -v ~/.jobops-data:/app/data \
                     ghcr.io/dakheera47/job-ops:latest
                   ```
                5. Check the status endpoint: `GET /api/jobops/status`
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 1),

        new PluginInstruction(
            Title: "API Returning Errors",
            Content: """
                If API calls return errors:

                1. Verify the container is healthy: `GET /api/jobops/health`
                2. Check container logs: `docker logs jobops --tail 50`
                3. Ensure Basic Auth credentials match between config and container
                4. Check that the LLM provider is configured in job-ops settings
                5. For pipeline errors, check if extractors are healthy:
                   `GET /api/jobops/extractors/health`
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 2),

        new PluginInstruction(
            Title: "Data Persistence",
            Content: """
                All data (SQLite database, generated PDFs) is stored in the
                mounted data directory (default: ~/.jobops-data).

                To back up: copy the entire directory.
                To reset: stop the container, delete the directory, restart.

                The container creates /app/data/pdfs automatically on first start.
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 3)
    ];

    public static List<PluginInstruction> GetApiInstructions() =>
    [
        new PluginInstruction(
            Title: "GET /api/jobops/status",
            Content: """
                Returns container and plugin status.

                **Response:**
                ```json
                {
                  "isRunning": true,
                  "hostPort": 3005,
                  "containerId": "abc123def456",
                  "imageVersion": "ghcr.io/dakheera47/job-ops:latest",
                  "containerState": "running"
                }
                ```
                """,
            Category: InstructionCategory.Api,
            Order: 1),

        new PluginInstruction(
            Title: "GET /api/jobops/jobs",
            Content: """
                Lists jobs with optional filtering.

                **Query Parameters:**
                - `status` - Filter by status (discovered, ready, applied, etc.)
                - `source` - Filter by source (linkedin, indeed, etc.)
                - `search` - Full-text search
                - `sortBy` - Sort field (default: discoveredAt)
                - `sortOrder` - asc or desc (default: desc)
                - `limit` - Page size (default: 50)
                - `offset` - Skip N results

                ```bash
                curl "http://localhost:5234/api/jobops/jobs?status=ready&sortBy=suitabilityScore&sortOrder=desc"
                ```
                """,
            Category: InstructionCategory.Api,
            Order: 2),

        new PluginInstruction(
            Title: "POST /api/jobops/pipeline/run",
            Content: """
                Starts a scrape + score + tailor pipeline.

                **Request Body:**
                ```json
                {
                  "extractors": ["linkedin", "indeed"],
                  "searchTerms": ["software engineer", "backend developer"],
                  "location": "San Francisco, CA",
                  "maxJobsPerSource": 50
                }
                ```

                **Response:** Pipeline run status with ID for tracking.
                """,
            Category: InstructionCategory.Api,
            Order: 3),

        new PluginInstruction(
            Title: "Container Management Endpoints",
            Content: """
                **POST /api/jobops/restart** - Restart the Docker container.
                **POST /api/jobops/pull** - Pull the latest image and restart.
                **POST /api/jobops/stop** - Stop the container.
                **POST /api/jobops/start** - Start a stopped container.
                **GET /api/jobops/logs** - Get recent container logs.
                """,
            Category: InstructionCategory.Api,
            Order: 4)
    ];
}
