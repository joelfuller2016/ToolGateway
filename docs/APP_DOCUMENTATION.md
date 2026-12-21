# ToolGateway -- Application Documentation

> Generated: 2026-04-09 | Version: Based on codebase analysis of `src/ToolGateway.Host`

---

## 1. Overview

**ToolGateway** is a modular local API gateway built with ASP.NET Core (.NET 10) and Blazor Server. It wraps external tools, local applications, and third-party services behind a unified REST API with a web-based dashboard. It serves as the central hub for the job automation pipeline, providing plugin management, reverse proxy routing, service discovery, and local app lifecycle management.

| Property | Value |
|----------|-------|
| **Tech Stack** | .NET 10, ASP.NET Core, Blazor Server, EF Core, SQLite, YARP |
| **Port** | `5234` (default, configurable via `urls`) |
| **Database** | SQLite (`toolgateway.db`; where it is kept: [Database location](#database-location)) |
| **UI** | Blazor Server (Interactive SSR) at `https://localhost:5001` |
| **License** | Private |
| **Repository** | `joelfuller2016/ToolGateway` |

### Key Capabilities

- **Plugin System** -- 13 registered plugins with lifecycle management, health checks, auto-update
- **Reverse Proxy** -- YARP-based HTTP forwarding to 7+ backend services
- **Service Discovery** -- REST API for apps to find each other by type or tag
- **Local App Manager** -- Register, scan, launch, stop, git pull/push local applications
- **Self-Improver AI** -- Built-in AI plugin for iterative prompt refinement and skill learning
- **Settings Management** -- Persistent key-value configuration store
- **Test Runner** -- Discover and execute plugin tests from the dashboard

---

## 2. Architecture Diagram

```mermaid
graph TD
    subgraph Clients
        Browser["Browser / Blazor UI"]
        MCP["MCP / CLI Clients"]
        Apps["Other Apps"]
    end

    subgraph ToolGateway["ToolGateway (Port 5234)"]
        API["REST API<br/>/api/*"]
        Proxy["YARP Reverse Proxy<br/>/proxy/{name}/*"]
        Blazor["Blazor Server UI"]
        PM["PluginManager"]
        Discovery["Service Discovery"]
        LocalApps["Local App Service"]
        Settings["Settings Service"]
        DB[(SQLite<br/>toolgateway.db)]
    end

    subgraph Plugins["13 Plugins"]
        OpenCli["OpenCLI"]
        FlareSolverr["FlareSolverr"]
        JobSpy["JobSpy"]
        ResumeMatcher["Resume Matcher AI"]
        AiCounsel["AI Counsel"]
        SelfImprover["Self-Improver"]
        JobOps["JobOps (Docker)"]
        RxResume["Reactive Resume (Docker)"]
        LinkedInPlugins["LinkedIn MCP / Easy Apply /<br/>Jobs Scraper"]
        JobFunnel["JobFunnel"]
        JobSync["JobSync"]
    end

    subgraph ProxiedServices["Proxied Backend Services"]
        ResumeBuilder["Resume Builder :5255"]
        EmailTracker["Job Email Tracker :5253"]
        ZeroRouter["ZeroRouter :5256"]
        FlareSvc["FlareSolverr :8191"]
        ScraperAPI["Job Scraper API :8002"]
        ScraperUI["Job Scraper UI :3001"]
        BoardEngine["Job Board Engine :5050"]
    end

    Browser --> Blazor
    MCP --> API
    Apps --> API
    Apps --> Proxy

    API --> PM
    API --> Discovery
    API --> LocalApps
    API --> Settings
    PM --> DB
    Settings --> DB
    LocalApps --> DB
    Discovery --> DB

    Proxy --> ResumeBuilder
    Proxy --> EmailTracker
    Proxy --> ZeroRouter
    Proxy --> FlareSvc
    Proxy --> ScraperAPI
    Proxy --> ScraperUI
    Proxy --> BoardEngine

    PM --> OpenCli
    PM --> FlareSolverr
    PM --> JobSpy
    PM --> ResumeMatcher
    PM --> AiCounsel
    PM --> SelfImprover
    PM --> JobOps
    PM --> RxResume
    PM --> LinkedInPlugins
    PM --> JobFunnel
    PM --> JobSync
```

---

## 3. Data Flow Diagram

```mermaid
flowchart LR
    Client["Client Request"] --> Gateway["ToolGateway :5234"]

    Gateway -->|"/proxy/zerorouter/*"| ZR["ZeroRouter :5256"]
    Gateway -->|"/proxy/job-email-tracker/*"| JET["Email Tracker :5253"]
    Gateway -->|"/proxy/resume-builder/*"| RB["Resume Builder :5255"]
    Gateway -->|"/proxy/job-scraper-api/*"| JSA["Scraper API :8002"]
    Gateway -->|"/proxy/flaresolverr/*"| FS["FlareSolverr :8191"]

    Gateway -->|"/api/plugins"| PM["Plugin Manager"]
    Gateway -->|"/api/discovery"| SD["Service Discovery"]
    Gateway -->|"/api/local-apps"| LA["Local App Manager"]
    Gateway -->|"/api/settings"| SS["Settings Store"]

    PM --> DB[(SQLite)]
    SD --> DB
    LA --> DB
    SS --> DB

    SD -->|"Health Probes"| ZR
    SD -->|"Health Probes"| JET
    SD -->|"Health Probes"| RB
```

---

## 4. Database Schema

### Database location

The single-user host keeps all the state it writes for itself in one SQLite database: settings,
proxy connections, local apps and the Self-Improver tables below (memory, skills, research cache and
logs). SQLite keeps its `-wal` and `-shm` files beside it. At startup the host takes the first of these
that is set:

1. `Database:Path` (environment variable `Database__Path`): the database's absolute file path.
2. `HEYSTACK_DATA_DIR`: the data folder that the Heystack hub's launcher sets for each app. The
   database is `toolgateway.db` in it, so it survives a redeploy and the hub's backups include it.
3. `toolgateway.db` in the content root (`src/ToolGateway.Host` under `dotnet run`). Under the hub the
   content root is the release folder, which the next deploy replaces.

The host creates the folder that holds the database when it is missing, and logs the path it chose
once at startup (`SQLite database: <path> (<which rule chose it>)`). As with the `Auth` section, a value
the host cannot use stops it at startup instead of putting the database somewhere else: a
`Database:Path` that is empty (a JSON `null` included), relative (`data\toolgateway.db`,
`C:toolgateway.db` or `\toolgateway.db`), malformed (a control character, `|`, `*`, `?`, `"`, `<`, `>` or
a `:` after the drive, in any name as written, even one that a later `..` removes), a list or an object,
or that names a folder; any other key under `Database`, or one value for the whole section; and a
`HEYSTACK_DATA_DIR` that is relative or malformed or that names a file. The error names the setting but
not its value. So does the error when the folder cannot be created, which gives the reason (such as
access denied, or a file in the way) instead of the path. `HEYSTACK_DATA_DIR` is read only when
`Database:Path` is not set, and an empty value counts as not set. Both are read once, at startup.

A new location starts with a new, empty database: the host does not copy one from elsewhere. To keep
the data of a host that ran with its database in the content root, stop it and copy `toolgateway.db`,
with any `toolgateway.db-wal` and `toolgateway.db-shm`, to the new location before it starts there.

An account worker ([account-mode.md](account-mode.md)) keeps its database, `toolgateway.sqlite`, and
its data-protection keys in its account directory, and reads neither setting.

Nothing else the single-user host writes belongs with the database:

- Proxy logs, the Tool Agent's tool list and its tool embeddings are held in memory only.
- Plugin checkouts and the tools they install stay at each plugin's `LocalPath`; the Plugins page's
  update clones a plugin that has none into `%LOCALAPPDATA%\ToolGateway\plugins\<name>`. JobOps and
  Reactive Resume keep their containers' data in their own `DataDir`. These are code, or other
  applications' data, and none of them is under the content root.
- A Tool Agent stdio server without a `WorkingDirectory` starts in the host's working folder
  ([TOOL_CATALOG.md](TOOL_CATALOG.md)); give it one if it writes files of its own.
- ASP.NET Core keeps its data-protection keys where it does by default (on Windows, in the user
  profile). They protect only short-lived values, antiforgery tokens and the dashboard's circuit state,
  so new keys cost no more than reloading an open dashboard page.

### Table: `ProxyApiSettings`

Stores configuration for reverse-proxied backend services.

| Column | Type | Description |
|--------|------|-------------|
| `Id` | INTEGER PK | Auto-increment ID |
| `Name` | TEXT UNIQUE | Service name (e.g., "zerorouter") |
| `BaseUrl` | TEXT | Upstream URL (e.g., "http://localhost:5256") |
| `Description` | TEXT | Human-readable description |
| `Enabled` | INTEGER | 1 = active, 0 = disabled |
| `TimeoutSeconds` | INTEGER | Request timeout (default: 30) |
| `DefaultHeadersJson` | TEXT | JSON object of default headers |
| `TagsJson` | TEXT | JSON array of tags for discovery |
| `ServiceType` | TEXT | Type identifier (e.g., "ai-router", "email-tracker") |

### Table: `AppSettings`

General-purpose key-value configuration store.

| Column | Type | Description |
|--------|------|-------------|
| `Key` | TEXT PK | Setting key (e.g., "Proxy:MaxLogEntries") |
| `Value` | TEXT | Setting value |
| `Description` | TEXT | Human-readable description |
| `Category` | TEXT | Grouping category (default: "General") |
| `LastModified` | DATETIME | Last update timestamp |

### Table: `LocalApps`

Registered local applications managed by the gateway.

| Column | Type | Description |
|--------|------|-------------|
| `Id` | INTEGER PK | Auto-increment ID |
| `Name` | TEXT | Application name |
| `Description` | TEXT | Optional description |
| `LocalPath` | TEXT UNIQUE | Filesystem path to the app |
| `GitRemoteUrl` | TEXT | Git remote URL |
| `GitBranch` | TEXT | Current git branch |
| `LaunchCommand` | TEXT | Shell command to start the app |
| `AppType` | TEXT | Application type identifier |
| `Port` | INTEGER | Port the app listens on |
| `IsEnabled` | INTEGER | 1 = enabled |
| `LastSynced` | TEXT | Last git sync timestamp |
| `LastLaunched` | TEXT | Last launch timestamp |
| `AddedAt` | TEXT | Registration timestamp |

### Table: `AppComponents`

Launchable sub-components of a local app (e.g., backend + frontend).

| Column | Type | Description |
|--------|------|-------------|
| `Id` | INTEGER PK | Auto-increment ID |
| `LocalAppId` | INTEGER FK | Parent LocalApp ID |
| `Name` | TEXT | Component name |
| `LaunchCommand` | TEXT | Shell command to start |
| `WorkingDirectory` | TEXT | Working directory override |
| `Port` | INTEGER | Port this component uses |
| `Order` | INTEGER | Launch order |
| `IsEnabled` | INTEGER | 1 = enabled |

### Table: `ProcessLogs` (SelfImprover Plugin)

| Column | Type | Description |
|--------|------|-------------|
| `Id` | BIGINT PK | Auto-increment ID |
| `Timestamp` | DATETIME | Log timestamp |
| `Operation` | TEXT | Operation type (refine, reflect, evaluate, research, chat, learn, recall) |
| `AppName` | TEXT | Target application name |
| `TaskType` | TEXT | Task classification |
| `InputSummary` | TEXT | Truncated input (500 chars) |
| `OutputSummary` | TEXT | Truncated output (500 chars) |
| `DurationMs` | INTEGER | Execution time in milliseconds |
| `TokensUsed` | INTEGER | LLM tokens consumed |
| `ModelUsed` | TEXT | Model identifier |
| `Score` | REAL | Quality score |
| `Success` | INTEGER | 1 = success |
| `ErrorMessage` | TEXT | Error details if failed |
| `MetadataJson` | TEXT | Extra context as JSON |

### Table: `Reflections` (SelfImprover Plugin)

| Column | Type | Description |
|--------|------|-------------|
| `Id` | INTEGER PK | Auto-increment |
| `AppName` | TEXT | Application context |
| `TaskType` | TEXT | Task classification |
| `ReflectionText` | TEXT | Self-analysis content |
| `ContextSummary` | TEXT | Summarized context |
| `Outcome` | TEXT | Result: improved, unchanged, worse, unknown |
| `CreatedAt` | DATETIME | Creation timestamp |

### Table: `Skills` (SelfImprover Plugin)

| Column | Type | Description |
|--------|------|-------------|
| `Id` | INTEGER PK | Auto-increment |
| `AppName` | TEXT | Application context |
| `TaskType` | TEXT | Task classification |
| `SkillName` | TEXT | Learned skill name |
| `Description` | TEXT | Skill description |
| `PromptTemplate` | TEXT | Associated prompt template |
| `ExampleInput` | TEXT | Example input |
| `ExampleOutput` | TEXT | Example output |
| `SuccessCount` | INTEGER | Times used successfully |
| `FailCount` | INTEGER | Times failed |
| `LastUsed` | DATETIME | Last usage timestamp |
| `CreatedAt` | DATETIME | Creation timestamp |

### Table: `PromptVersions` (SelfImprover Plugin)

| Column | Type | Description |
|--------|------|-------------|
| `Id` | INTEGER PK | Auto-increment |
| `AppName` | TEXT | Application context |
| `TaskType` | TEXT | Task classification |
| `PromptText` | TEXT | Full prompt content |
| `Score` | REAL | Quality score |
| `EvaluationCount` | INTEGER | Number of evaluations |
| `ParentId` | INTEGER | Parent version (evolution chain) |
| `Generation` | INTEGER | Evolution generation (default: 1) |
| `IsActive` | INTEGER | 1 = currently active prompt |
| `CreatedAt` | DATETIME | Creation timestamp |

### Table: `ImprovementPlans` (SelfImprover Plugin)

| Column | Type | Description |
|--------|------|-------------|
| `Id` | INTEGER PK | Auto-increment |
| `Title` | TEXT | Plan title |
| `Description` | TEXT | Plan details |
| `Category` | TEXT | performance, quality, reliability, feature |
| `Priority` | TEXT | P0, P1, P2, P3 |
| `Status` | TEXT | proposed, approved, in-progress, completed, rejected |
| `SourceAnalysis` | TEXT | Analysis that generated this plan |
| `SuggestedActionsJson` | TEXT | JSON array of action items |
| `Impact` | TEXT | Expected impact description |
| `CreatedAt` | DATETIME | Creation timestamp |
| `UpdatedAt` | DATETIME | Last update |
| `CompletedAt` | DATETIME | Completion timestamp |

### Table: `ResearchResults` (SelfImprover Plugin)

| Column | Type | Description |
|--------|------|-------------|
| `Id` | INTEGER PK | Auto-increment |
| `Query` | TEXT | Search query |
| `Source` | TEXT | web, github, mcp |
| `ResultSummary` | TEXT | Summarized results |
| `RawDataJson` | TEXT | Raw response data |
| `Relevance` | REAL | Relevance score |
| `CreatedAt` | DATETIME | Creation timestamp |
| `ExpiresAt` | DATETIME | Cache expiration |

### Table: `MemoryEntries` (SelfImprover Plugin)

| Column | Type | Description |
|--------|------|-------------|
| `Id` | INTEGER PK | Auto-increment |
| `Category` | TEXT | fact, preference, pattern, insight |
| `Key` | TEXT | Memory key |
| `Value` | TEXT | Memory value |
| `Confidence` | REAL | Confidence score (default: 1.0) |
| `Source` | TEXT | Origin of this memory |
| `CreatedAt` | DATETIME | Creation timestamp |
| `LastAccessed` | DATETIME | Last access timestamp |
| `AccessCount` | INTEGER | Number of retrievals |

---

## 5. API Endpoints

### Plugin Management

| Method | Path | Description |
|--------|------|-------------|
| GET | `/api/plugins` | List all registered plugins with metadata |
| GET | `/api/plugins/{name}` | Get plugin type and status |
| GET | `/api/plugins/{name}/instructions` | Get plugin documentation |
| POST | `/api/admin/update/{plugin}` | Git pull + post-install for a plugin repo |

### Instructions

| Method | Path | Description |
|--------|------|-------------|
| GET | `/api/instructions` | Get all plugin instructions |
| GET | `/api/instructions/{category}` | Filter by category (Setup, Usage, Configuration, Troubleshooting, Api) |

### Test Runner

| Method | Path | Description |
|--------|------|-------------|
| GET | `/api/tests` | Discover all available tests |
| POST | `/api/tests/run` | Run all plugin tests |
| POST | `/api/tests/{plugin}/run` | Run tests for a specific plugin |
| POST | `/api/tests/{plugin}/{test}/run` | Run a single test |

### Settings

| Method | Path | Description |
|--------|------|-------------|
| GET | `/api/settings` | Get all settings (optional `?category=`) |
| GET | `/api/settings/categories` | List setting categories |
| GET | `/api/settings/{key}` | Get a single setting |
| POST | `/api/settings` | Create or update a setting |
| DELETE | `/api/settings/{key}` | Delete a setting |

### Proxy Configuration

| Method | Path | Description |
|--------|------|-------------|
| GET | `/api/proxy/apis` | List all proxy API configurations |
| GET | `/api/proxy/apis/{name}` | Get a specific proxy config |
| POST | `/api/proxy/apis` | Add or update a proxy API |
| DELETE | `/api/proxy/apis/{name}` | Remove a proxy API |
| GET | `/api/proxy/logs` | Get proxy logs (optional `?apiName=`) |
| DELETE | `/api/proxy/logs` | Clear all proxy logs |

### Service Discovery

| Method | Path | Description |
|--------|------|-------------|
| GET | `/api/discovery` | List all services with health status (optional `?tag=` or `?type=`) |
| GET | `/api/discovery/lookup/{serviceType}` | Find a service by type |

### Local App Management

| Method | Path | Description |
|--------|------|-------------|
| GET | `/api/local-apps` | List all registered local apps |
| GET | `/api/local-apps/{id}` | Get a specific app |
| POST | `/api/local-apps` | Register a new app |
| PUT | `/api/local-apps/{id}` | Update an app |
| DELETE | `/api/local-apps/{id}` | Remove an app |
| POST | `/api/local-apps/{id}/pull` | Git pull for an app |
| POST | `/api/local-apps/{id}/push` | Git push for an app |
| POST | `/api/local-apps/scan` | Scan a folder for apps to register |
| POST | `/api/local-apps/{id}/launch` | Launch an app process |
| POST | `/api/local-apps/{id}/stop` | Stop a running app process |
| GET | `/api/local-apps/{id}/docs` | List documentation files in app directory |
| GET | `/api/local-apps/{id}/docs/read` | Read a specific doc file (`?file=`) |

### Reverse Proxy Pass-Through

| Method | Path | Description |
|--------|------|-------------|
| ANY | `/proxy/{apiName}/{**catchAll}` | Forward request to upstream service |

### Health Checks

| Method | Path | Description |
|--------|------|-------------|
| GET | `/health` | Full health check |
| GET | `/health/live` | Liveness probe (process is up) |
| GET | `/health/ready` | Readiness probe |
| GET | `/health/plugins` | Plugin health checks only |

### Help

| Method | Path | Description |
|--------|------|-------------|
| GET | `/api/help` | Auto-generated API documentation |

---

## 6. Plugin System

### Architecture

Plugins implement the `IPlugin<TConfig>` interface (or extend `PluginBase<TConfig>`). Each plugin:
1. Declares immutable `PluginMetadata` (name, display name, description, version, tags)
2. Registers its own HTTP routes via `RegisterRoutes(IEndpointRouteBuilder)`
3. Has a strongly-typed configuration class implementing `IPluginConfig`
4. Supports lifecycle states: Unloaded, Initializing, Ready, Error, Disabled
5. Optionally provides health checks, test suites, and documentation instructions

### Registered Plugins (13)

| Plugin | Type | Description |
|--------|------|-------------|
| **OpenCLI** | Daemon | Natural language CLI tool (Node.js daemon on port 19825) |
| **FlareSolverr** | Daemon | Cloudflare bypass proxy (port 8191) |
| **JobSpy** | Daemon | Python job scraper (port 8765) |
| **Resume Matcher AI** | Service | AI-powered resume-to-job matching via ZeroRouter |
| **AI Counsel** | Service | Multi-model AI deliberation via ZeroRouter |
| **Self-Improver** | Service | Iterative AI prompt refinement, skills, memory |
| **JobOps** | Docker | Docker-managed job tracking container (port 3005) |
| **Reactive Resume** | Docker Compose | Resume builder stack (port 3010) |
| **LinkedIn MCP** | Documentation | LinkedIn MCP server reference |
| **LinkedIn Easy Apply** | Documentation | LinkedIn Easy Apply bot reference |
| **JobFunnel** | Documentation | JobFunnel scraper reference |
| **JobSync** | Documentation | JobSync reference |
| **LinkedIn Jobs Scraper** | Documentation | LinkedIn jobs scraper reference |

### Plugin Lifecycle

1. `RegisterServices()` -- DI registration (before `Build()`)
2. `InitializeAsync()` -- Configuration validation, daemon startup
3. `RegisterRoutes()` -- HTTP endpoint registration
4. `ShutdownAsync()` -- Graceful cleanup

---

## 7. Features List

- Blazor Server dashboard with interactive UI
- 13 modular plugins with independent lifecycle management
- YARP reverse proxy with logging middleware for 7+ backend services
- Service discovery with health probing (by tag, by type)
- Local app registration, scanning, launch/stop, git pull/push
- App component management (multi-process apps)
- Per-plugin health checks with ASP.NET Core health check system
- Auto-update plugin git repos on startup with post-install commands
- Plugin test discovery and execution
- Documentation browsing for local apps (README.md, docs/*.md)
- Persistent settings store with categories
- Proxy request/response body logging
- OpenAPI documentation endpoint

---

## 8. Configuration Reference

### appsettings.json

| Section | Key | Default | Description |
|---------|-----|---------|-------------|
| `Database` | `Path` | -- | Absolute path of the SQLite database file; without it, `toolgateway.db` in `HEYSTACK_DATA_DIR` or the content root (see [Database location](#database-location)) |
| `Proxy` | `MaxLogEntries` | `1000` | Max proxy log entries in memory |
| `Proxy` | `MaxBodyLogSize` | `8192` | Max body size captured in proxy logs (bytes) |
| `Proxy:Apis[]` | `Name` | -- | Service identifier |
| `Proxy:Apis[]` | `BaseUrl` | -- | Upstream URL |
| `Proxy:Apis[]` | `ServiceType` | -- | Type for service discovery |
| `Proxy:Apis[]` | `Tags` | `[]` | Tags for filtering |
| `Proxy:Apis[]` | `TimeoutSeconds` | `30` | Request timeout |
| `Plugins:*` | `Enabled` | `true` | Enable/disable plugin |
| `Plugins:*` | `RepositoryUrl` | -- | Git clone URL |
| `Plugins:*` | `LocalPath` | -- | Local filesystem path |
| `Plugins:*` | `PostInstallCommand` | -- | Command after git clone/pull |

### Proxied Services (Pre-configured)

| Name | BaseUrl | ServiceType | Description |
|------|---------|-------------|-------------|
| `resume-builder` | `http://localhost:5255` | `resume-builder` | Resume Builder |
| `job-email-tracker` | `http://localhost:5253` | `email-tracker` | Job Email Tracker |
| `zerorouter` | `http://localhost:5256` | `ai-router` | ZeroRouter AI |
| `flaresolverr` | `http://localhost:8191` | `flaresolverr` | FlareSolverr |
| `job-scraper-api` | `http://localhost:8002` | `job-scraper` | Job Scraper API |
| `job-scraper-ui` | `http://localhost:3001` | `job-scraper-ui` | Job Scraper Frontend |
| `job-board-engine` | `http://localhost:5050` | `job-board` | Job Board Engine |

---

## 9. Pipeline Integration

ToolGateway is the **central hub** of the job automation pipeline:

```mermaid
graph LR
    TG["ToolGateway :5234"]

    TG -->|"Proxy"| ZR["ZeroRouter :5256<br/>AI Model Routing"]
    TG -->|"Proxy"| JET["Email Tracker :5253<br/>Gmail Scanning"]
    TG -->|"Proxy"| RB["Resume Builder :5255<br/>ATS Scoring"]
    TG -->|"Proxy"| JSA["Job Scraper :8002<br/>Multi-site Scraping"]
    TG -->|"Proxy"| JBE["Job Board Engine :5050<br/>Board Discovery"]

    JET -->|"AI via"| ZR
    RB -->|"AI via"| ZR
    JSA -->|"Cloudflare via"| FS["FlareSolverr :8191"]

    JET -->|"Discovery API"| TG
    RB -->|"Discovery API"| TG
```

- **Service Discovery**: Apps call `GET /api/discovery/lookup/{type}` at startup to find each other
- **Reverse Proxy**: All inter-service communication can route through `/proxy/{name}/...`
- **AI Routing**: All AI requests from any app flow through ZeroRouter (proxied by ToolGateway)
- **Health Monitoring**: Dashboard shows real-time health of all services

---

## 10. Authentication

ToolGateway authenticates every endpoint. Configuration lives in the `Auth` section of
`appsettings.json` and is validated at startup; an invalid section stops the host instead of
running open. That covers malformed hashes, unknown scopes, duplicate key names or key hashes, a
JWT authority without an audience, and any setting with the wrong shape:

- an explicit null where true or false belongs (`"Enabled": null` would otherwise turn
  authentication off);
- a list or an object where a single value belongs (`"Enabled": [false]`);
- a value that cannot be converted (an invalid `ExpiresAt`);
- an object or a list given as one string, such as a JSON value in a single `Auth__Jwt` or
  `Auth__ApiKeys` environment variable (set each property separately instead, for example
  `Auth__Jwt__Authority`).

A null for an optional setting (`Jwt:Authority`, `ExpiresAt`) or an empty key list means "not set".

### Credentials

| Credential | How it is sent | Validated against |
|------------|----------------|-------------------|
| Gateway API key (`tgk_…`) | `X-API-Key: tgk_…` or `Authorization: Bearer tgk_…` | SHA-256 hashes in `Auth:ApiKeys` (constant-time compare) |
| OAuth 2.0 / OIDC access token (JWT) | `Authorization: Bearer <jwt>` | `Auth:Jwt:Authority` discovery + `Auth:Jwt:Audience` |
| Account worker key (account mode only) | `Authorization: Bearer <worker key>` | The worker's `TOOLGATEWAY_ACCOUNT_KEY` (SHA-256, constant-time compare) |

Scopes: `gateway.admin` (satisfies every scope), `tools.invoke`, `chat`. JWT scopes are read
from `scope` (space-delimited) or `scp` claims.

### Access rules

| Surface | Requirement |
|---------|-------------|
| `/health/live` | Anonymous |
| `/mcp` (mapped only when `Mcp:ApiKey` is set) | The `Mcp:ApiKey` bearer, checked first; exempt from the rule below |
| Everything else (`/api/*`, plugin routes, `/proxy/*`, `/health`, `/openapi`, dashboard) | `gateway.admin` (an API key, a JWT, or a listed [tailnet user](#tailnet-sign-in) through Tailscale Serve), **or** a direct local caller |

The `Mcp:ApiKey` bearer is not a gateway credential and opens no other route. `/mcp` needs none:
its own key is checked before gateway authentication runs, and gateway authorization exempts the
endpoint, so an MCP client sends only that bearer. In account mode `Mcp:ApiKey` is the worker key.

A *direct local caller* must satisfy all of: loopback remote address, a loopback `Host` header
(`localhost`, `127.0.0.1`, `[::1]`), no forwarding headers (`X-Forwarded-For`, `Forwarded`,
`X-Real-IP`, …), and no gateway credential on the request: no `X-API-Key`, no
`Authorization: Bearer tgk_…`, and, when `Auth:Jwt` is configured, no bearer token at all. An
`Authorization` header meant for a proxied backend (Basic, or a bearer token while JWT is off) does
not count, so local tools can send a backend's own credential through `/proxy`. A request that
presents an invalid gateway credential is rejected even from localhost.

`Auth:TrustLoopbackForInternal` **defaults to `false`** in code. The shipped `appsettings.json`
turns it on for local development, and the host logs a warning at startup whenever it is on.
The `Host` header and missing forwarding headers are client-influenced, so a reverse proxy that
rewrites `Host` to `localhost` and strips forwarding headers could make remote traffic look
local. Set it to `false` on any exposed deployment.

Dashboard pages and the built-in self-tests call the gateway's own API from the server through one
named HTTP client, `ToolGateway.Self` (`GatewayHttpClients.Self` in `ToolGateway.Contracts`). That
client's requests to the gateway's own loopback address and port carry a random credential that the
gateway creates at each start (never stored, logged, or shown) and that grants `gateway.admin`; the
gateway accepts it only from direct local connections. No other client carries it: not the default
`HttpClient`, not other named clients, and not the proxy's forwarded requests. The self client follows
no redirects, so the credential cannot travel on to another host. It goes in `Authorization: Bearer`,
or in `X-API-Key` when the request already carries an `Authorization` header for a proxied backend
(an API Tester request with the backend's own credential); a gateway credential the caller set is
sent unchanged. The pages send paths relative to the client's base address, the gateway's own
loopback address, so their calls work with `TrustLoopbackForInternal` off whichever address or
hostname the browser used to open the dashboard (the gateway must listen on a loopback or wildcard
address). Use the self client only for the gateway's calls to itself, never to fetch a URL that a
caller or a model supplied.

The self client's base address comes from the gateway's own listeners, in this order:

1. an explicitly bound loopback listener, HTTP before HTTPS;
2. an HTTP wildcard listener, reached as `127.0.0.1`;
3. an HTTPS wildcard listener, reached as `localhost`, the name development certificates cover.

None of these works for HTTPS on a wildcard address with a certificate issued only for the
machine's name. In that case either add a plain HTTP loopback listener such as
`http://127.0.0.1:5235`, which is then preferred, or set `Auth:SelfCallBaseAddress` to a loopback URL
on one of the gateway's ports whose name the certificate covers, such as `https://localhost:5001`.
Certificate validation is never turned off.

Proxy logs (`GET /api/proxy/logs`) store `[REDACTED]` in place of `Authorization`,
`Proxy-Authorization`, `X-API-Key`, `X-Auth-Token`, `Cookie`, and `Set-Cookie` header values, and of
Tailscale Serve's `Tailscale-User-*` identity headers.

Proxied requests never carry the gateway credential: `/proxy/{name}/…` removes `X-API-Key` and every
`Tailscale-User-*` identity header, and removes `Authorization` when the gateway authenticated with it
(a `tgk_` key, or the OAuth token when `Auth:Jwt` is configured), before the backend's
`DefaultHeaders` are applied. Put a backend's own
credential in its `DefaultHeaders`; an `Authorization` header sent for the backend alongside
`X-API-Key`, or by a direct local caller, is forwarded unchanged.

> **Tunnels and reverse proxies connect from loopback.** Tailscale Funnel/Serve, Cloudflare
> Tunnel, and nginx all reach the gateway from `127.0.0.1`, and Funnel does not guarantee
> forwarding headers. Never publish `/api`, `/proxy`, or the dashboard through a tunnel — mount
> only public surfaces that require a scope. Tailscale strips the mount path before forwarding,
> so the target must include the same prefix:
>
> ```bash
> tailscale funnel --bg --set-path /v1 http://127.0.0.1:5234/v1
> ```
>
> The one exception is Tailscale Serve (tailnet only, not Funnel) with tailnet sign-in, below.

### Tailnet sign-in

Off by default. Without it, a browser on the tailnet cannot use the dashboard or API through the
gateway's Tailscale Serve address: it cannot attach an API key, and Serve connects from loopback
but keeps the browser's `Host`, so its requests are not direct local callers. Tailnet sign-in uses
the identity Serve adds instead. Serve puts the signed-in tailnet user's login in
`Tailscale-User-Login` (replacing any value the client sent), and the gateway signs a listed login
in as a `gateway.admin` principal named by the login, with the authentication method `tailnet`.

| Setting | Meaning |
|---------|---------|
| `Auth:Tailnet:AllowedLogins` | Tailnet login names, such as `user@example.com`, matched ignoring case. Empty, the default, turns tailnet sign-in off. |
| `Auth:Tailnet:Hosts` | The `Host` of the Serve address as browsers send it, port included, such as `machine.tailnet.ts.net:8449` (a browser leaves out `:443`), matched ignoring case. Required with `AllowedLogins`. |

Both are lists of non-empty strings, checked at startup and on reload like the rest of `Auth`, with
entries numbered `0`, `1`, …: an object, a named entry, or a single value set over a list (an
`Auth__Tailnet__AllowedLogins` environment variable over a list in `appsettings.json`, say) is
rejected rather than read as some other list. Valid changes apply without a restart. A request is signed in only when all of these hold, and is
otherwise left as it was (unauthenticated, never refused for that reason alone):

1. `AllowedLogins` is set. Not every tailnet user, nor every user a node is shared with, should be
   an admin.
2. The peer address is loopback. Serve connects from loopback; any other peer reached the port
   another way and could send any header.
3. `Host` equals one of `Hosts`. Other front doors to the same port, such as cloudflared, another
   proxy, or another Serve or Funnel address, also connect from loopback but send another name. This
   also defeats DNS rebinding.
4. No `Cf-Connecting-IP`, `Cf-Ray` or `Cf-Access-Jwt-Assertion` header. Cloudflare forwards headers
   a client sends, so a request through a Cloudflare tunnel could carry a made-up
   `Tailscale-User-Login`; Cloudflare adds the first two to every request (the third behind
   Cloudflare Access), and a client cannot remove them.
5. No gateway credential: no `X-API-Key` (even an empty one), no bearer gateway key or account worker
   key, and no bearer token at all when `Auth:Jwt` is set. A key or token is judged on its own, so an
   invalid one is still rejected and a scoped one is never raised to admin.
6. The request is not one that a page from another site makes in the background. Serve adds the
   identity to every request from the user's device, including requests that a page from another
   site, or another app on the tailnet, makes in the same browser; without this check such a page
   could act as the user (cross-site request forgery). Such a request is simply not signed in, so it
   gets 401:
   - a POST, PUT, PATCH or DELETE when `Sec-Fetch-Site` is `cross-site` or `same-site`, or when it
     sends an `Origin` that is not one of the Serve origins, `https://` followed by a `Hosts` entry
     (`null` never is);
   - a GET or HEAD when `Sec-Fetch-Site` is `cross-site` or `same-site` and it is not a top-level
     navigation (`Sec-Fetch-Mode: navigate` with `Sec-Fetch-Dest: document`): an image, script,
     frame or fetch from another page is not signed in, while a link the user clicks on another site
     still opens the dashboard.

   OPTIONS is not checked, and requests without these headers (scripts and tools) are not affected.
   The dashboard's own requests are same-origin: its pages are interactive Blazor components with no
   HTML forms, and its Blazor connection (the negotiate POST, then a WebSocket) comes from the
   dashboard's own origin.
7. Exactly one `Tailscale-User-Login`, and it is on the list. Serve sends none for tagged devices
   and Funnel requests.

An open dashboard page keeps a live connection (a Blazor circuit) with the sign-in it was opened
with, and its pages call services directly. When `Auth:Tailnet` stops listing that login, tailnet
sign-in is turned off, or the `Auth` configuration becomes invalid, the connection's auth state
drops at the change, and its next activity from the browser (an event such as a click, a
navigation, a JavaScript call, or the acknowledgement of an update the server pushed) is refused,
which ends the connection. Listing the login again does not reopen it; reloading the page signs in
again under the current settings.

For the gateway the Heystack hub runs at `127.0.0.1:5203` and publishes with Tailscale Serve at
`https://toriesdesktop-1.tail85d2f2.ts.net:8449/`, set these in the gateway's environment (add more
logins as `Auth__Tailnet__AllowedLogins__1` and so on):

```powershell
$env:Auth__Tailnet__AllowedLogins__0 = "<tailnet login, such as user@example.com>"
$env:Auth__Tailnet__Hosts__0 = "toriesdesktop-1.tail85d2f2.ts.net:8449"
```

Limits:

- Any process on the gateway's machine can connect from loopback with these headers, so turn
  tailnet sign-in on only where local processes are trusted, as with `TrustLoopbackForInternal`.
  While `TrustLoopbackForInternal` is on, such a process is already a direct local caller; with it
  off, tailnet sign-in gives local processes admin access again.
- The rule depends on Tailscale Serve replacing any `Tailscale-User-*` header a client sends,
  `Tailscale-User-Login` included, and adding none for tagged devices and Funnel requests, as the
  hub's own tailnet sign-in does. Check this on the deployed host.
- The checks on GET and HEAD rely on the `Sec-Fetch-*` headers that current browsers send; for a
  browser that sends none, only the `Origin` check on POST, PUT, PATCH and DELETE applies. A page
  from another site can also still send the browser to a gateway address as a top-level navigation
  (a link or a redirect), which is signed in like a link the user clicks. With no CORS policy that
  page cannot read the result, but a GET that does something still runs, such as
  `/health/plugins` (whose checks can start processes), a GET through `/proxy`, or a plugin's GET
  route.

### Account workers

An account worker ([account-mode.md](account-mode.md)) keeps gateway authentication on. It replaces
every inherited setting, so it has no API keys, no OAuth settings, no tailnet sign-in, and
`TrustLoopbackForInternal` off: every caller of a worker connects over loopback. Its only
credential is its worker key, which the account portal sends as `Authorization: Bearer` and which
the worker's own middleware checks first, together with the worker's route filter. Gateway
authentication then accepts the same key, which need not start with `tgk_`, as the principal
`account-portal` (`account:<account id>`) with `gateway.admin`, bounded by that route filter. Like
every gateway credential, `/proxy` would never forward it, and account workers refuse `/proxy` in
any case.

### Minting an API key

```bash
cd src/ToolGateway.Host
dotnet run -- generate-api-key --name workstation --scopes chat,tools.invoke --expires-days 90
```

The command prints the plaintext key once, then the `Auth:ApiKeys` entry for it: `Name`,
`KeyHash`, `Scopes`, `Enabled` and, with `--expires-days`, `ExpiresAt`. Keep the key only in the
client. Put every field of the entry in configuration, preferably environment variables or user
secrets rather than a committed file; each key needs its own index (`0`, `1`, …). Environment
variables work without any setup (PowerShell shown; use `export` in bash):

```powershell
$env:Auth__ApiKeys__0__Name = "workstation"
$env:Auth__ApiKeys__0__KeyHash = "<KeyHash from the output>"
$env:Auth__ApiKeys__0__Scopes__0 = "chat"
$env:Auth__ApiKeys__0__Scopes__1 = "tools.invoke"
$env:Auth__ApiKeys__0__ExpiresAt = "<ExpiresAt from the output>"
```

User secrets need a one-time `dotnet user-secrets init` in `src/ToolGateway.Host`, which adds a
`UserSecretsId` to the project, and are loaded only in the Development environment. Then set the
same keys, for example `dotnet user-secrets set "Auth:ApiKeys:0:KeyHash" "<KeyHash from the output>"`.

The bundled discovery clients in `clients/` call `/api/discovery`, an internal endpoint, so their key
needs the `gateway.admin` scope; a `chat` or `tools.invoke` key gets 403 there, even from localhost:

```bash
dotnet run -- generate-api-key --name discovery-client --scopes gateway.admin --expires-days 90
```

Give that key to the client in `TOOLGATEWAY_API_KEY`, or as the `apiKey` (.NET) or `api_key`
(Python) argument; the clients send it as `X-API-Key`.

### OAuth / OIDC

```json
"Auth": {
  "Jwt": {
    "Authority": "https://login.example.com/",
    "Audience": "toolgateway",
    "RequireHttpsMetadata": true
  }
}
```

Any OIDC provider that issues JWT access tokens (Entra ID, Auth0, Keycloak, Authentik, Okta)
works. Grant the scopes above to client applications in the identity provider.

`Auth:Enabled` and `Auth:Jwt` are applied once at startup, because the authorization policies and
JWT bearer validation cannot be rebuilt at runtime. `appsettings.json` reloads are validated: a
reload that changes either setting, or that is otherwise invalid (for example a malformed key hash,
a setting with the wrong shape, or a value that cannot be converted, such as a non-boolean
`Auth:Enabled`), is rejected. While a rejected configuration is in place, every protected request is denied with
401/403 (including JWT-authenticated requests and hosts that started with auth disabled) until the
gateway is restarted or the previous values are restored; `/health/live` stays available. Valid API
key changes apply without a restart.
