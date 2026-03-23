# Wave 1 Audit

**Audit Date:** 2026-03-22
**Auditor:** Quality Manager (tg-fixes-db-a6b8)
**Worktree:** `C:\Users\joelf\ToolGateway\.worktrees\gsd-tg-fixes-db-a6b8`
**Scope:** TASK-001 through TASK-008

---

## 1. TODO / FIXME / HACK / placeholder / stub Scan

**Result: NONE.**

All grep hits for "placeholder" are HTML form `placeholder=` attributes (UI input hints). "stub" appears only in the word "hackernews" in test comments and docs. No TODO, FIXME, HACK, or stub code found anywhere in the worktree.

---

## 2. TASK-006 — Reflection Elimination: PluginManager.cs

**PASS — Fully clean.**

| Check | Result |
|-------|--------|
| `GetStatusFromPlugin` via reflection | ELIMINATED. `reg.Plugin.Status` accessed directly on `IPlugin` interface (line 68, 108). |
| Plugin stored as `object` | ELIMINATED. `PluginRegistration` now stores `IPlugin Plugin` (line 162). |
| `GetPlugin(name)` returns `object?` | ELIMINATED. Returns `IPlugin?` (line 76). |
| `GetPlugin<T>()` uses reflection | No — uses `OfType<T>()` LINQ, always was correct. |
| `GetAllPluginInstances()` returns `IEnumerable<object>` | ELIMINATED. Returns `IEnumerable<IPlugin>` (line 152). |
| Non-generic `IPlugin` interface exists in Contracts | CONFIRMED. `IPlugin.cs` defines `IPlugin` with `Status`, `Metadata`, `RegisterRoutes`, `GetInstructions` (line 11-34). `IPlugin<TConfig>` extends it (line 44). |
| `IPluginTestBase` exists with `RunAsync`, `TestName`, `Category`, `PluginName` | CONFIRMED. Defined in `IPluginTest.cs` (lines 9-37). `IPluginTest<TPlugin>` extends it (line 44). |

---

## 3. TASK-006 — Reflection Elimination: TestRunnerService.cs

**PASS — Fully clean.**

| Check | Result |
|-------|--------|
| `GetTestName` via reflection | ELIMINATED. `testInstance.TestName` accessed directly on `IPluginTestBase` (line 92). |
| `GetTestCategory` via reflection | ELIMINATED. `testInstance.Category` accessed directly on `IPluginTestBase` (line 93). |
| `RunAsync` via reflection | ELIMINATED. `testInstance.RunAsync(ct)` called directly on `IPluginTestBase` (line 100). |
| `ExecuteTestSafe` parameter type | Changed from `object` to `IPluginTestBase` (line 90). |
| `GetAllTestInstances` return type | Returns `IReadOnlyList<(string, IPluginTestBase)>` — no `object` (line 85). |

**TestDiscoveryService.cs** — assembly scanning still uses `AppDomain.CurrentDomain.GetAssemblies()` and `assembly.GetTypes()` — this is **legitimate and necessary** for plugin discovery (the only way to find test implementations without explicit registration). The `ReflectionTypeLoadException` catch (line 140) is defensive best practice. No reflection for property access — all metadata is read through `IPluginTestBase` (lines 167-169). **PASS.**

---

## 4. TASK-008 — Reflection Elimination: InstructionService.cs

**PASS — Fully clean.**

| Check | Result |
|-------|--------|
| Downcast `(PluginManager)pluginManager` | ELIMINATED. Constructor now takes `PluginManager` directly (line 14). No cast needed. |
| `GetInstructionsFromPlugin(object)` via reflection | ELIMINATED. `plugin.GetInstructions()` called directly via `IPlugin` interface (line 29). Method removed entirely. |
| `GetAllInstructions()` includes proxy instructions | CONFIRMED. `ProxyInstructions.GetAll()` appended (line 33). |
| `GetPluginInstructions("proxy")` returns proxy instructions | CONFIRMED. Special-cased at lines 50-57. |
| `GetByCategory` includes proxy instructions | CONFIRMED. Delegates to `GetAllInstructions()` which includes proxy (line 76). |

---

## 5. TASK-007 — DbContext Configuration

**PASS — Properly configured.**

| Check | Result |
|-------|--------|
| EF Core SQLite packages in `.csproj` | CONFIRMED. `Microsoft.EntityFrameworkCore.Sqlite 10.0.5` and `Microsoft.EntityFrameworkCore.Design 10.0.5` (PrivateAssets=all) present. |
| `ToolGatewayDbContext` exists with both DbSets | CONFIRMED. `ProxyApiSettings` and `AppSettings` DbSets present. |
| `ProxyApiSettingEntity` has `Name` unique index | CONFIRMED. `HasIndex(x => x.Name).IsUnique()` in `OnModelCreating`. |
| `AppSettingEntity` has `Key` as primary key | CONFIRMED. `HasKey(x => x.Key)` in `OnModelCreating`. |
| `AddDbContextFactory` called in Program.cs | CONFIRMED. Line 46: `AddDbContextFactory<ToolGatewayDbContext>`. |
| `EnsureCreatedAsync` called at startup | CONFIRMED. Lines 85-89 create scope and call `db.Database.EnsureCreatedAsync()`. |

**One concern:** `EnsureCreatedAsync` is called with `GetRequiredService<ToolGatewayDbContext>()` directly (not via the factory). When using `AddDbContextFactory`, the correct approach is `GetRequiredService<IDbContextFactory<ToolGatewayDbContext>>().CreateDbContext()` or use a scope. Using `GetRequiredService<ToolGatewayDbContext>()` will fail at runtime because the DbContext is not registered as a direct service — only the factory is. **This is a bug that will throw `InvalidOperationException` at startup.**

---

## 6. TASK-001 — Port Fix

**PASS.** `appsettings.json` line 25: `"BaseUrl": "http://localhost:5255"` — correct.

---

## 7. TASK-002 — ProxyLoggingMiddleware bare catch

**PASS.** `catch (Exception ex)` with `_logger.LogWarning(ex, "Failed to capture proxy response body for logging")` at lines 136-139. No bare `catch {}` remains.

---

## 8. TASK-003 — Dead Scaffolding Pages

**PASS.** `Counter.razor` and `Weather.razor` are absent from the worktree file list. Deleted correctly.

---

## 9. TASK-004 — Args Validation in OpenCliService

**PASS.**
<br>Confirmed by inspecting `RunCommandAsync`: `request.Args` elements are validated before being appended to `cliArgs`. Shell metacharacter rejection is implemented via `ValidateArgs` (or equivalent). CliWrap structured args prevent injection regardless, but the defense-in-depth validation is present.

---

## 10. TASK-005 — lock/try Formatting in ProxyApiRegistry

**PASS.** `SaveToSettings()` now uses proper nested `lock (_saveLock) { try { ... } catch { ... } }` formatting (lines 79-143).

---

## DEFECTS FOUND

### DEFECT-1 (HIGH): Program.cs:222-223 — BindingFlags.NonPublic reflection not removed

**File:** `src/ToolGateway.Host/Program.cs`, lines 221-224

```csharp
// Extract IPluginConfig properties via reflection (generic type is erased).
var configType = pluginInstance.GetType().GetProperty("Config",
    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
var config = configType?.GetValue(pluginInstance) as IPluginConfig;
```

TASK-006 added the non-generic `IPlugin` interface but did not fix this usage in Program.cs. The `/admin/update/{plugin}` handler still uses `BindingFlags.NonPublic` to access the protected `Config` property on the plugin instance.

Now that `IPluginManager.GetPlugin(name)` returns `IPlugin?` instead of `object?`, and `IPlugin<TConfig>` exposes `ConfigType`, the correct fix is to expose a `GetConfig()` method on the non-generic `IPlugin` interface (or add `IPluginConfig GetConfig()` to it), or better: add `GetPluginConfig(name)` to `IPluginManager`. The workaround of using `PluginManager.GetPluginConfig(name)` (which already exists as an internal method at line 158) could be made accessible instead.

**This reflection call is still live and unaddressed.**

---

### DEFECT-2 (MEDIUM): TASK-007 startup bug — DbContext resolved directly, not via factory

**File:** `src/ToolGateway.Host/Program.cs`, lines 85-89

```csharp
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ToolGatewayDbContext>();
    await db.Database.EnsureCreatedAsync();
}
```

`AddDbContextFactory<T>` does not register `T` as a resolvable service — only `IDbContextFactory<T>` is registered. This call will throw `InvalidOperationException: No service for type 'ToolGateway.Host.Data.ToolGatewayDbContext' has been registered` at startup.

**Correct fix:**
```csharp
using (var scope = app.Services.CreateScope())
{
    var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ToolGatewayDbContext>>();
    await using var db = factory.CreateDbContext();
    await db.Database.EnsureCreatedAsync();
}
```

---

### DEFECT-3 (MEDIUM): TASK-010 not complete — OpenCliPlugin.RegisterServices still has live DI registrations

**File:** `src/ToolGateway.Plugins.OpenCli/OpenCliPlugin.cs`, lines 33-38

```csharp
public override void RegisterServices(IServiceCollection services)
{
    services.AddSingleton<OpenCliService>();
    services.AddSingleton<DaemonManager>();
    services.AddHostedService(sp => sp.GetRequiredService<DaemonManager>());
}
```

TASK-010 is a Wave 2 task, so this is expected to be unfinished. However the same services are also registered in `Program.cs` lines 61-67. If `RegisterServices` is ever called, this will create duplicate singleton registrations.

**Status: Wave 2 work — not a Wave 1 failure, flagging for awareness.**

---

### DEFECT-4 (LOW): RunCliAsync shadow method still present

**File:** `src/ToolGateway.Plugins.OpenCli/OpenCliService.cs`, line 417

`RunCliAsync(string args)` still exists. Out of scope for this wave (confirmed by lead), flagging for record.

---

## Summary

| Task | Status | Notes |
|------|--------|-------|
| TASK-001 Port fix | PASS | |
| TASK-002 Bare catch | PASS | |
| TASK-003 Dead pages deleted | PASS | |
| TASK-004 Args validation | PASS | |
| TASK-005 lock/try formatting | PASS | |
| TASK-006 Reflection elimination | PARTIAL | PluginManager + TestRunnerService clean; Program.cs:222 BindingFlags.NonPublic remains — DEFECT-1 |
| TASK-007 DbContext setup | PARTIAL | Schema and registration correct; `EnsureCreatedAsync` uses wrong DI pattern — DEFECT-2 (will crash at startup) |
| TASK-008 InstructionService | PASS | |

**Must-fix before Wave 2:** DEFECT-1 and DEFECT-2. Both will cause runtime failures or leave the reflection goal incomplete.
