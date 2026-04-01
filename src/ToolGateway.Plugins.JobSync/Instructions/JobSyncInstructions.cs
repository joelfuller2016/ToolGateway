using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobSync.Instructions;

/// <summary>
/// Provides documentation instructions for the JobSync plugin covering setup, usage,
/// configuration, troubleshooting, and API reference.
/// </summary>
public static class JobSyncInstructions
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
                JobSync requires Node.js 18 or later and npm.

                1. Download Node.js from https://nodejs.org/ (LTS recommended)
                2. Verify: `node --version` and `npm --version`
                3. Node.js 18+ is required for the Next.js 14 runtime used by JobSync
                """,
            Category: InstructionCategory.Setup,
            Order: 1),

        new PluginInstruction(
            Title: "What Is JobSync",
            Content: """
                JobSync is a self-hosted Next.js application with Shadcn UI that tracks job applications
                with AI-powered features. It runs entirely on your machine — no cloud accounts required.

                Key capabilities:
                - Track applications across stages: Applied, Screening, Interview, Offer, Rejected
                - AI resume review with improvement suggestions
                - Job description matching and fit scoring
                - Task and follow-up logging per application
                - Analytics dashboard for job search insights

                GitHub: https://github.com/Gsync/jobsync (MIT license, 463+ stars)
                """,
            Category: InstructionCategory.Setup,
            Order: 2),

        new PluginInstruction(
            Title: "Installation",
            Content: """
                ToolGateway handles the initial setup automatically when the plugin is enabled:

                1. The repository is auto-cloned to `~/.jobsync-repo` (configurable via `LocalPath`)
                2. `npm install` runs automatically after cloning to install all dependencies
                3. Once installed, start the application with:

                ```bash
                cd ~/.jobsync-repo
                npm run dev
                ```

                The app will be available at http://localhost:3000 by default.

                To manually clone:
                ```bash
                git clone https://github.com/Gsync/jobsync.git ~/.jobsync-repo
                cd ~/.jobsync-repo
                npm install
                ```
                """,
            Category: InstructionCategory.Setup,
            Order: 3),

        new PluginInstruction(
            Title: "Database Setup",
            Content: """
                By default, JobSync uses local storage in the browser for lightweight persistence.
                For persistent server-side storage, you can configure a database:

                1. Copy `.env.example` to `.env.local` in the repo root
                2. Set your `DATABASE_URL` (supports PostgreSQL, SQLite, or MySQL via Prisma)
                3. Run migrations: `npm run db:migrate`

                For quick personal use, no database configuration is needed — local storage works
                out of the box.
                """,
            Category: InstructionCategory.Setup,
            Order: 4)
    ];

    public static List<PluginInstruction> GetUsageInstructions() =>
    [
        new PluginInstruction(
            Title: "Dashboard Overview",
            Content: """
                The main dashboard provides a Kanban-style view of all your job applications.
                Applications are organized across stages:

                - **Applied** — submitted applications awaiting response
                - **Screening** — initial phone screens or recruiter calls
                - **Interview** — technical and behavioral interview rounds
                - **Offer** — received and under consideration
                - **Rejected** — closed applications

                Drag cards between columns to update status. Each card shows the company,
                role title, date applied, and any pending tasks.
                """,
            Category: InstructionCategory.Usage,
            Order: 1),

        new PluginInstruction(
            Title: "AI Resume Review",
            Content: """
                The AI resume review feature analyzes your resume and provides actionable feedback:

                1. Navigate to the Resume tab in JobSync
                2. Paste your resume text or upload a PDF
                3. Optionally paste a target job description for tailored feedback
                4. Click "Review" to get AI-powered suggestions

                Feedback covers: formatting, keyword optimization, quantifiable achievements,
                ATS compatibility, and role-specific improvement recommendations.

                Requires an AI provider configured in `.env.local` (see Configuration).
                """,
            Category: InstructionCategory.Usage,
            Order: 2),

        new PluginInstruction(
            Title: "Job Matching",
            Content: """
                Job matching compares your resume against a job description to produce a fit score:

                1. Open any application in the dashboard
                2. Click "Match Resume" and paste the job description
                3. JobSync returns a percentage match score with a breakdown by skill category

                Use this to prioritize which applications to pursue or to identify skill gaps
                before applying.
                """,
            Category: InstructionCategory.Usage,
            Order: 3),

        new PluginInstruction(
            Title: "Task Logging",
            Content: """
                Each application has a task list to track follow-up actions:

                - Thank-you emails to send after interviews
                - Interview prep notes and scheduled practice sessions
                - Recruiter follow-up reminders
                - Research tasks (company culture, tech stack, team)

                Tasks support due dates and completion tracking. Overdue tasks are highlighted
                on the dashboard.
                """,
            Category: InstructionCategory.Usage,
            Order: 4),

        new PluginInstruction(
            Title: "Analytics",
            Content: """
                The Analytics section visualizes your job search performance over time:

                - **Applications per week** — track your application velocity
                - **Response rate** — percentage of applications that received any response
                - **Time-to-response** — average days from application to first contact
                - **Stage conversion rates** — how many applications progress to each stage
                - **Top sources** — which job boards or referrals yield the most interviews

                Use the date range selector to filter by time period.
                """,
            Category: InstructionCategory.Usage,
            Order: 5)
    ];

    public static List<PluginInstruction> GetConfigurationInstructions() =>
    [
        new PluginInstruction(
            Title: "Environment Variables",
            Content: """
                Create a `.env.local` file in the `~/.jobsync-repo` directory.
                Copy from `.env.example` as a starting point:

                ```bash
                cp ~/.jobsync-repo/.env.example ~/.jobsync-repo/.env.local
                ```

                Key environment variables:

                ```env
                # App
                NEXTAUTH_URL=http://localhost:3000
                NEXTAUTH_SECRET=your-secret-here

                # Database (optional — defaults to local storage)
                DATABASE_URL=file:./dev.db

                # AI Provider (required for resume review and job matching)
                OPENAI_API_KEY=sk-...
                ```
                """,
            Category: InstructionCategory.Configuration,
            Order: 1),

        new PluginInstruction(
            Title: "AI Provider Setup",
            Content: """
                JobSync supports multiple AI providers for resume review and job matching features:

                **OpenAI (default):**
                ```env
                OPENAI_API_KEY=sk-your-key-here
                OPENAI_MODEL=gpt-4o   # optional, defaults to gpt-3.5-turbo
                ```

                **Local LLMs via Ollama:**
                ```env
                OLLAMA_BASE_URL=http://localhost:11434
                OLLAMA_MODEL=llama3
                ```

                If no AI provider is configured, AI features will be disabled but all other
                tracking and analytics functionality remains available.
                """,
            Category: InstructionCategory.Configuration,
            Order: 2),

        new PluginInstruction(
            Title: "Customization Options",
            Content: """
                JobSync supports several customization options:

                **Custom application stages:**
                Edit `src/config/stages.ts` to add, remove, or rename pipeline stages
                to match your job search workflow.

                **Custom fields:**
                Add custom fields to application cards via the settings panel in the UI.

                **Port:**
                Change the dev server port in `package.json` or via:
                ```bash
                npm run dev -- -p 3001
                ```

                **Build for production:**
                ```bash
                npm run build
                npm run start
                ```
                """,
            Category: InstructionCategory.Configuration,
            Order: 3)
    ];

    public static List<PluginInstruction> GetTroubleshootingInstructions() =>
    [
        new PluginInstruction(
            Title: "Node.js Version Issues",
            Content: """
                If you see errors like "unsupported engine" or ESM import failures:

                1. Check your Node.js version: `node --version`
                2. JobSync requires Node.js 18 or later — upgrade if below 18
                3. Use `nvm` to manage Node.js versions:
                   ```bash
                   nvm install 20
                   nvm use 20
                   ```
                4. On Windows, ensure the new Node.js version is on your PATH after install
                5. Delete `node_modules` and re-run `npm install` after upgrading Node.js
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 1),

        new PluginInstruction(
            Title: "Build Errors",
            Content: """
                If `npm install` or `npm run dev` fails:

                1. Delete `node_modules` and reinstall:
                   ```bash
                   cd ~/.jobsync-repo
                   rm -rf node_modules .next
                   npm install
                   ```
                2. Check for a `.env.local` file — some builds require it even with placeholder values
                3. Ensure `npm` is up to date: `npm install -g npm@latest`
                4. On Windows, run in a terminal with appropriate permissions if you see EPERM errors
                5. Check the GitHub issues page for known build problems:
                   https://github.com/Gsync/jobsync/issues
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 2),

        new PluginInstruction(
            Title: "AI Feature Connectivity",
            Content: """
                If AI features (resume review, job matching) are not working:

                1. Verify your AI provider API key is set in `.env.local`
                2. Restart the dev server after changing `.env.local` — Next.js does not hot-reload env files
                3. Check the browser console for API errors (401 = bad key, 429 = rate limit)
                4. For Ollama: ensure the Ollama server is running (`ollama serve`) before starting JobSync
                5. Confirm the configured model is downloaded:
                   ```bash
                   ollama list
                   ollama pull llama3   # if not listed
                   ```
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 3)
    ];

    public static List<PluginInstruction> GetApiInstructions() =>
    [
        new PluginInstruction(
            Title: "GitHub Repository",
            Content: """
                JobSync is an open-source project maintained by Gsync.

                **Repository:** [https://github.com/Gsync/jobsync](https://github.com/Gsync/jobsync)

                - License: MIT
                - Stars: 463+
                - Language: TypeScript (Next.js 14, Shadcn UI, Tailwind CSS)
                - Issues and feature requests: https://github.com/Gsync/jobsync/issues
                - Discussions: https://github.com/Gsync/jobsync/discussions

                Contributions welcome — see `CONTRIBUTING.md` in the repository.
                """,
            Category: InstructionCategory.Api,
            Order: 1),

        new PluginInstruction(
            Title: "Integration Status",
            Content: """
                This plugin is **documentation-only**. ToolGateway provides:

                - Automatic repository cloning to `~/.jobsync-repo`
                - `npm install` execution after clone
                - Git pull updates via the standard plugin update mechanism
                - Status reporting via `GET /api/jobsync/status`

                JobSync itself runs **independently** as a Next.js application.
                There is no HTTP proxy or API bridge between ToolGateway and the JobSync UI.

                To run JobSync:
                ```bash
                cd ~/.jobsync-repo
                npm run dev
                ```

                Then open http://localhost:3000 in your browser.
                """,
            Category: InstructionCategory.Api,
            Order: 2)
    ];
}
