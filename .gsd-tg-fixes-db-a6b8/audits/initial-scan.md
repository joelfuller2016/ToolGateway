# ToolGateway Initial Quality Audit

**Scan Date:** 2026-03-22
**Scanner:** Quality Manager (tg-fixes-db-a6b8)
**Scope:** `src/ToolGateway.Contracts`, `src/ToolGateway.Host`, `src/ToolGateway.Plugins.OpenCli`

---

## Summary

Overall the codebase is clean. No critical security vulnerabilities found. The main issues are:

1. **Scaffolding leftovers** (Weather.razor, Counter.razor) — dead pages from Blazor template, unused and misleading
2. **Reflection overuse** — Status, Config, and test metadata accessed via reflection instead of interfaces
3. **appsettings.json file-write pattern** — ProxyApiRegistry writes mutable settings directly to appsettings.json (this is the planned migration target)
4. **CancellationToken.None in Blazor UI** — Blazor pages don't honor request cancellation when navigating away
5. **RunCliAsync shadow method** — OpenCliService has a near-duplicate internal method that splits string args; only used in one place and fragile
6. **Commented-out code lines** — Several inline comments describe code that isn't there (suggestive of commented-out prior implementations)

---

## Category 1: TODO / FIXME / HACK / XXX Comments

**Result: NONE FOUND.**
Zero matches for `TODO`, `FIXME`, `HACK`, or `XXX` across all source files.

---

## Category 2: Placeholder / Stub Implementations

### 2a. Scaffolding Pages (Low-Risk but Dead Code)

| File | Issue |
|------|-------|
| `ToolGateway.Host/Components/Pages/Weather.razor` | Blazor template demo page. Generates fake weather data with `Random.Shared`, uses `Task.Delay(500)` for simulated async. Has no link in NavMenu but is reachable at `/weather`. Zero gateway value. |
| `ToolGateway.Host/Components/Pages/Counter.razor` | Blazor template counter page at `/counter`. No nav link but reachable. Zero gateway value. |

**Recommendation:** Delete both files. They expose dead routes and create confusion.

### 2b. PluginBase.cs — Task.CompletedTask returns (Acceptable Pattern)

| File | Lines | Details |
|------|-------|---------|
| `ToolGateway.Contracts/PluginBase.cs` | 60, 74 | `InitializeAsync` and `ShutdownAsync` return `Task.CompletedTask`. These are **virtual base implementations** with documented intent to be overridden. This is the correct pattern — not a stub. |

**Verdict:** Not a defect. Documented correctly.

### 2c. PluginManager.cs — Task.CompletedTask in RegisterPlugin (Acceptable Pattern)

| File | Lines | Details |
|------|-------|---------|
| `ToolGateway.Host/Services/PluginManager.cs` | 47, 51 | `RegisterPlugin` is synchronous but returns `Task` for interface compatibility. `Task.CompletedTask` is correct here. |

**Verdict:** Not a defect.

### 2d. OpenCliService.cs — Empty list returns on failure (Acceptable Pattern)

| File | Lines | Details |
|------|-------|---------|
| `ToolGateway.Plugins.OpenCli/OpenCliService.cs` | 90, 101 | `ListCommandsAsync` returns `[]` on failure. Callers treat an empty list as "CLI not available." Logged with `LogWarning`. |

**Verdict:** Acceptable defensive pattern, not a stub.

---

## Category 3: Hardcoded Secrets / Credentials

**Result: NONE FOUND** in source code.

`appsettings.json` contains only localhost URLs and port numbers — no passwords, API keys, or tokens. The documentation in `ProxyInstructions.cs` uses placeholder text (`"Authorization": "Bearer my-token"`) as example strings in human-readable documentation, not functional code.

---

## Category 4: Debug Logging (console.log, Debug.WriteLine)

**Result: NONE FOUND.**
All logging goes through `ILogger<T>` with appropriate levels (`LogInformation`, `LogWarning`, `LogError`, `LogDebug`). No `Console.WriteLine` or `Debug.WriteLine` anywhere.

One `LogDebug` usage is intentional — `OpenCliService.cs:69` notes "Daemon not running - this is expected, don't log full stack trace."

---

## Category 5: Commented-Out Code Blocks

**Result: No blocked-out code found.**
Comments exist but are all explanatory, not hiding removed implementations. Some examples of legitimate comments:

| File | Line | Comment Type |
|------|------|-------------|
| `OpenCliService.cs:111` | `// SECURITY: Validate site and command...` | Security annotation |
| `OpenCliService.cs:217` | `// git pull --ff-only origin main` | Describes the command being run |
| `OpenCliService.cs:243` | `// npm install --production` | Describes the command being run |
| `PluginManager.cs:118` | `// Continue initializing remaining plugins...` | Explains error-handling intent |

---

## Additional Issues Found (Not in Original 5 Categories)

### A. Reflection Used to Access Plugin Status and Config (Medium Severity)

| File | Lines | Issue |
|------|-------|-------|
| `ToolGateway.Host/Services/PluginManager.cs` | 165-168 | `GetStatusFromPlugin` uses `plugin.GetType().GetProperty("Status")` to get plugin status — bypasses the type system because the plugin is stored as `object`. |
| `ToolGateway.Host/Program.cs` | 205-207 | `/admin/update/{plugin}` handler uses `System.Reflection.BindingFlags.NonPublic` to access the `Config` property on a plugin instance — accessing a `protected` property through reflection. |
| `ToolGateway.Host/Services/TestRunnerService.cs` | 161-168 | `GetTestName` and `GetTestCategory` use reflection to read interface properties. |
| `ToolGateway.Host/Services/TestDiscoveryService.cs` | 176-185 | Same pattern for discovering test names, plugin names, categories via reflection. |

**Root cause:** Plugin instances are stored as `object` in `PluginRegistration` because the generic type `TConfig` is erased. This forces reflection workarounds throughout the host. The `IPluginManager.GetPlugin(name)` returning `object?` propagates this.

**Recommendation:** Add a non-generic `IPlugin` base interface exposing `Status`, `Metadata`, and a non-generic `IPluginConfig GetConfig()` method. Then `PluginRegistration` can store `IPlugin` instead of `object`, eliminating all these reflection calls.

### B. CancellationToken.None in Blazor UI Pages (Low-Medium Severity)

All Blazor page async calls pass `CancellationToken.None`. When a user navigates away, the in-flight operations cannot be cancelled. This can cause:
- Unnecessary work after page disposal
- Potential ObjectDisposedException if the component is disposed mid-await

| File | Occurrences |
|------|-------------|
| `Tests.razor` | Lines 250, 293, 333 |
| `Logs.razor` | Lines 152, 203 |
| `Setup.razor` | Lines 189, 224, 259 |
| `Plugins.razor` | Line 195 |

**Recommendation:** Implement `IDisposable` with a `CancellationTokenSource` per page, cancelled in `Dispose()`. Pass the token to all async calls.

### C. ProxyApiRegistry Writes to appsettings.json (Design Issue — Migration Target)

`ProxyApiRegistry.SaveToSettings()` reads, modifies, and atomically overwrites `appsettings.json`. This is:
- Fragile: formatting/comments in appsettings.json are lost on save
- Not suitable for read-only deployment environments
- A known issue per the PROJECT.md — migration to SQLite is planned

**Status:** Acknowledged in project scope. This is the primary migration target.

### D. RunCliAsync Shadow Method in OpenCliService (Minor Smell)

`OpenCliService.cs:390` — `RunCliAsync(string args)` splits args by space and delegates to `RunCliStructuredAsync`. This is fragile if any argument contains spaces (e.g., a file path). It appears to be legacy glue that should either be removed or made private and safe.

**Recommendation:** Remove `RunCliAsync` if no external callers exist; all callers should use `RunCliStructuredAsync` directly with proper argument arrays.

---

## Files Checked

- `ToolGateway.Contracts/PluginBase.cs`
- `ToolGateway.Contracts/IPlugin.cs`, `IPluginManager.cs`, `IPluginTest.cs`, `ITestRunnerService.cs`, `ICommandExecutor.cs`
- `ToolGateway.Host/Program.cs`
- `ToolGateway.Host/Services/PluginManager.cs`
- `ToolGateway.Host/Services/ProxyApiRegistry.cs`
- `ToolGateway.Host/Services/ProxyLoggingMiddleware.cs`
- `ToolGateway.Host/Services/ProxyInstructions.cs`
- `ToolGateway.Host/Services/TestRunnerService.cs`
- `ToolGateway.Host/Services/TestDiscoveryService.cs`
- `ToolGateway.Host/Services/GitUpdateService.cs`
- `ToolGateway.Host/Components/Pages/Home.razor`
- `ToolGateway.Host/Components/Pages/Weather.razor` (SCAFFOLDING)
- `ToolGateway.Host/Components/Pages/Counter.razor` (SCAFFOLDING)
- `ToolGateway.Host/Components/Pages/ProxyConfig.razor`
- `ToolGateway.Host/Components/Pages/ApiTester.razor`
- `ToolGateway.Host/Components/Layout/NavMenu.razor`
- `ToolGateway.Plugins.OpenCli/OpenCliService.cs`
- `ToolGateway.Host/appsettings.json`

---

## Prioritized Finding List

| # | Severity | Category | Finding |
|---|----------|----------|---------|
| 1 | HIGH | Design Smell | Reflection used to access plugin Status, Config, and test metadata — type erasure forces unsafe workarounds |
| 2 | MEDIUM | Dead Code | Weather.razor and Counter.razor are scaffolding leftovers with no business purpose |
| 3 | MEDIUM | Correctness | CancellationToken.None in 8+ Blazor page async calls — no cancellation on navigation |
| 4 | MEDIUM | Architecture | ProxyApiRegistry writes to appsettings.json — migration to SQLite is the planned fix |
| 5 | LOW | Code Smell | RunCliAsync(string) in OpenCliService is a fragile arg-splitting wrapper around RunCliStructuredAsync |
| 6 | NONE | — | No TODOs, FIXMEs, HAX, hardcoded secrets, or debug console logging found |

---

*Scan complete. Awaiting AUDIT_PLAN or wave-specific audit task from lead.*
