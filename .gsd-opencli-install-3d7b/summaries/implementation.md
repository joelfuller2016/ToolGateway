# OpenCLI Auto-Install & Integration Implementation

## Files Changed

### 1. `src/ToolGateway.Plugins.OpenCli/DaemonManager.cs`

**New public properties:**
- `InstalledVersion` (string?) - Detected or post-install opencli version
- `IsInstalled` (bool) - Whether opencli CLI is available
- `InstallError` (string?) - Last install failure message

**New methods:**
- `EnsureOpenCliInstalledAsync(ct)` - Private. Called at the start of `ExecuteAsync()` before any daemon work. Checks `opencli --version`, and if not found, runs `npm install -g @jackwener/opencli`, then verifies. Also clones the git repo to `LocalPath` if configured and directory doesn't exist, then runs `npm install --production` in the cloned repo.
- `InstallOpenCliAsync(ct)` - Private. Runs the npm global install and post-install verification. Sets `InstalledVersion` on success or `InstallError` on failure.
- `ReinstallAsync(ct)` - Public. Exposed for the `/api/opencli/install` endpoint and the Setup UI. Resets state, runs install, optionally clones repo.

**Modified `ExecuteAsync`:** Now calls `EnsureOpenCliInstalledAsync` before attempting daemon startup. If install fails, the method returns early with an error log.

### 2. `src/ToolGateway.Plugins.OpenCli/OpenCliPlugin.cs`

**Modified `/api/opencli/status` endpoint:** Now injects `DaemonManager` and returns installation status alongside daemon status:
- `Installed` (bool)
- `InstalledVersion` (string?)
- `InstallError` (string?)

**New endpoints:**
- `POST /api/opencli/install` - Triggers `ReinstallAsync()`. Returns 200 with version on success, 422 with error on failure.
- `POST /api/opencli/restart` - Triggers `RestartAsync()`. Returns 200 with `Restarted: true`.

### 3. `src/ToolGateway.Host/Components/Pages/Setup.razor`

**New dependency:** `@inject DaemonManager Daemon`

**New "OpenCLI Management" section** between preflight checks and documentation:
- Shows installation status (version or error)
- Shows daemon status (running + PID or not running)
- Shows Chrome extension connection status
- "Install OpenCLI" / "Reinstall OpenCLI" button (calls `Daemon.ReinstallAsync`)
- "Restart Daemon" button (calls `Daemon.RestartAsync`, disabled when not installed)
- "Refresh Status" button (re-runs all preflight checks)
- Action feedback messages (success/error alerts)

### 4. Health Checks (NO CHANGES NEEDED)

All three health checks were already performing real checks:
- `NodeHealthCheck` - Runs `node --version` via CliWrap
- `DaemonHealthCheck` - HTTP GET to daemon `/status` endpoint
- `ExtensionHealthCheck` - HTTP GET to daemon `/status`, parses `extensionConnected` JSON field

## Build Result

```
Build succeeded.
    0 Warning(s)
    0 Error(s)
```

## How It Works End-to-End

1. **App starts** -> `DaemonManager.ExecuteAsync` runs
2. Calls `EnsureOpenCliInstalledAsync`:
   - Checks if `opencli` is on PATH
   - If not, runs `npm install -g @jackwener/opencli`
   - Verifies with `opencli --version`
   - If `LocalPath` configured and missing, clones repo + `npm install`
3. If install succeeded, proceeds to start daemon (existing logic)
4. Health polling loop monitors daemon every 30s
5. Setup page shows real-time status and provides install/restart controls
6. API endpoints allow programmatic install/restart
