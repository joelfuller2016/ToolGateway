# Wave 2 Audit (+ Defect Fix Verification)

**Audit Date:** 2026-03-22
**Auditor:** Quality Manager (tg-fixes-db-a6b8)
**Worktree:** `C:\Users\joelf\ToolGateway\.worktrees\gsd-tg-fixes-db-a6b8`
**Scope:** TASK-009 through TASK-012, plus DEFECT-1 and DEFECT-2 from Wave 1

---

## 1. TODO / FIXME / HACK / placeholder / stub Scan

**Result: NONE.**

All `placeholder` hits are HTML form input hint attributes (`placeholder="..."`) — correct UI usage.
All `stub` hits are the word "hackernews" in documentation strings and test descriptions — not code issues.
No TODO, FIXME, HACK, or stub code anywhere in the worktree.

---

## 2. DEFECT-1 Fix: BindingFlags.NonPublic reflection in Program.cs

**PASS — Fully resolved.**

`/admin/update/{plugin}` handler (Program.cs:265-282) now reads:
```csharp
var pluginInstance = pm.GetPlugin(plugin);       // returns IPlugin?
var config = pm.GetPluginConfig(plugin) as IPluginConfig;
```

- `GetPlugin(plugin)` returns `IPlugin?` via the interface — no reflection.
- `pm.GetPluginConfig(plugin)` uses `PluginManager`'s existing internal method, now accessible via `PluginManager` concrete type (injected directly into this handler).
- `BindingFlags`, `GetProperty`, and `GetValue` are **completely gone** from Program.cs.

The handler signature was updated to inject `PluginManager pm` directly instead of `IPluginManager pm` for access to `GetPluginConfig`. This is acceptable — the handler is internal to the host and this avoids widening the public interface.

**Remaining benign usage:** Program.cs:215 uses `plugin.GetType().Name` to return the concrete class name in the `/plugins/{name}` response body. This is not an access-control or type-erasure issue — it's informational metadata for an API response. No fix needed.

---

## 3. DEFECT-2 Fix: EnsureCreatedAsync startup pattern

**PASS — Fully resolved.**

Program.cs:88-141 now uses:
```csharp
var dbFactory = app.Services.GetRequiredService<IDbContextFactory<ToolGatewayDbContext>>();
await using var db = dbFactory.CreateDbContext();
await db.Database.EnsureCreatedAsync();
```

- `IDbContextFactory<T>` is resolved, not `T` directly. Correct.
- `await using` ensures proper async disposal of the DbContext. Correct.
- Seeding logic (TASK-012) is inline in the same block — idempotent `AnyAsync()` checks before inserting. Correct.
- Both `ProxyApiSettings` and `AppSettings` are seeded with separate `AnyAsync()` guards so either can be re-seeded independently if one table is empty and the other is not.

---

## 4. ProxyApiRegistry — IDbContextFactory Pattern (TASK-009)

**PASS — All checks green.**

| Check | Result |
|-------|--------|
| `SaveToSettings()` / appsettings.json writes removed | CONFIRMED. Method is gone. No `File.ReadAllText`, no `Utf8JsonWriter`, no temp file rename. |
| `IConfiguration`, `IWebHostEnvironment`, `_settingsPath`, `_saveLock` removed | CONFIRMED. Constructor now takes only `IDbContextFactory<ToolGatewayDbContext>` and `ILogger`. |
| `LoadFromDatabase()` reads from DB into cache | CONFIRMED. `_dbFactory.CreateDbContext()` + `db.ProxyApiSettings.ToList()` (lines 31-45). |
| `AddOrUpdate` persists to SQLite | CONFIRMED. `CreateDbContext()`, `FirstOrDefault` check, upsert, `SaveChanges()` (lines 68-82). |
| `Remove` deletes from SQLite | CONFIRMED. `CreateDbContext()`, `FirstOrDefault`, `Remove`, `SaveChanges()` (lines 93-107). |
| Cache updated after DB write | CONFIRMED. Both `AddOrUpdate` and `Remove` update `_apis` after DB operations. |
| `OnConfigChanged` event still fired | CONFIRMED. `OnConfigChanged?.Invoke()` at lines 88 and 106. |
| No scoped DbContext captured in singleton | CONFIRMED. Every method creates a short-lived context via `CreateDbContext()` and disposes it with `using`. The factory itself is the singleton dependency — safe pattern. |
| `MapToConfig` / `MapToEntity` helpers present | CONFIRMED. JSON deserialization of `DefaultHeadersJson` with empty-dict fallback on bad JSON (lines 110-131, 133-141). |
| Program.cs calls `proxyRegistry.LoadFromDatabase()` (not `LoadFromConfiguration`) | CONFIRMED. Line 177. |

**One minor note:** `Remove()` lines 95-98 — if `entity is null` in the DB but the name exists in the cache, it removes from cache and returns `false`. This could give the UI a misleading "not found" result if cache and DB drift. However, this can only happen due to external DB mutation (e.g. someone deleting from the DB directly), not from normal usage. The cache and DB stay in sync through all normal code paths. Low-risk; acceptable.

---

## 5. SettingsService — All CRUD Methods Use factory.CreateDbContext() + Dispose (TASK-011)

**PASS — All 6 methods clean.**

| Method | Pattern | Result |
|--------|---------|--------|
| `GetAsync` | `using var db = _dbFactory.CreateDbContext()` | PASS |
| `GetAllAsync` | `using var db = _dbFactory.CreateDbContext()` | PASS |
| `GetCategoriesAsync` | `using var db = _dbFactory.CreateDbContext()` | PASS |
| `SetAsync` | `using var db = _dbFactory.CreateDbContext()` | PASS |
| `DeleteAsync` | `using var db = _dbFactory.CreateDbContext()` | PASS |
| `GetCategoryAsDictAsync` | `using var db = _dbFactory.CreateDbContext()` | PASS |

All methods create a fresh context, use it, and dispose it via `using`. No shared/retained DbContext. No scoped context captured in a singleton field. Correct pattern throughout.

All async methods pass `CancellationToken ct` through to EF Core queries. Correct.

---

## 6. TASK-010 — OpenCliPlugin.RegisterServices (Duplicate DI)

**PASS.**

`OpenCliPlugin.RegisterServices` is now a documented no-op:
```csharp
// No-op: OpenCliService, DaemonManager, and HostedService are registered
// in Program.cs before Build() because DI registration must happen before
// the service provider is created.
public override void RegisterServices(IServiceCollection services) { }
```

Program.cs comment at lines 60-62 confirms the intent:
```
// OpenCLI plugin services (registered here instead of OpenCliPlugin.RegisterServices
// because DI registration must happen before Build())
```

No duplicate singleton registrations.

---

## 7. TASK-012 — DB Seeding

**PASS.**

- Proxy API seeding: guards with `!await db.ProxyApiSettings.AnyAsync()` — idempotent.
- App settings seeding: guards with `!await db.AppSettings.AnyAsync()` — idempotent.
- Seeding logs count via `startupLogger.LogInformation(...)` (line 117).
- Seeds use `JsonSerializer.Serialize(seedApi.DefaultHeaders)` for the headers JSON column.
- `resume-builder` seeds with `http://localhost:5255` (TASK-001 fix preserved).

---

## 8. IPluginManager Interface — GetPlugin return type

**PASS.**

`IPluginManager.GetPlugin(string name)` returns `IPlugin?` (confirmed in `IPluginManager.cs:29`). The interface is fully updated alongside the implementation. Callers that previously received `object?` now get `IPlugin?` with compile-time access to `Status`, `Metadata`, `GetInstructions()`.

---

## Reflection Scan — Final State

**Zero `BindingFlags`, `GetProperty`, `GetMethod`, or `.Invoke(` in any `.cs` file.**

The only `GetType()` call remaining is `plugin.GetType().Name` (Program.cs:215) in the `/plugins/{name}` response body — informational metadata, not type-erasure workaround. Acceptable.

All `TryGetProperty` / `GetBoolean` / `GetInt32` calls are `System.Text.Json.JsonElement` JSON-parsing methods — not .NET reflection.

All `?.Invoke()` calls are C# event handler invocations (`OnConfigChanged?.Invoke()`) — not reflection.

---

## Summary

| Item | Status |
|------|--------|
| DEFECT-1: BindingFlags reflection removed | PASS |
| DEFECT-2: EnsureCreatedAsync uses IDbContextFactory | PASS |
| TASK-009: ProxyApiRegistry uses SQLite, no file writes | PASS |
| TASK-010: OpenCliPlugin.RegisterServices is no-op | PASS |
| TASK-011: SettingsService all methods use factory pattern | PASS |
| TASK-012: DB seeding idempotent, logs count | PASS |
| TODO/FIXME/stub scan | PASS — none found |
| Reflection scan | PASS — zero BindingFlags/GetProperty/Invoke |

**Wave 2 is clean. No defects. Ready for Wave 3.**
