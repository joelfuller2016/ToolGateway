# Plan Audit — TASK-001 through TASK-014

**Audit Date:** 2026-03-22
**Auditor:** Quality Manager (tg-fixes-db-a6b8)
**Input:** initial-scan.md findings cross-checked against 14 TASK-*.xml files

---

## Coverage Matrix

| Finding from Initial Scan | Covered by Task(s) | Status |
|---|---|---|
| appsettings.json port mismatch (resume-builder 5000 → 5255) | TASK-001 | COVERED |
| Bare `catch {}` in ProxyLoggingMiddleware | TASK-002 | COVERED |
| Dead scaffolding pages (Weather.razor, Counter.razor) | TASK-003 | COVERED |
| request.Args lacks shell metacharacter validation | TASK-004 | COVERED |
| lock/try formatting in ProxyApiRegistry.SaveToSettings | TASK-005 | COVERED |
| Reflection used for Status/Config/test metadata | TASK-006 | COVERED |
| ProxyApiRegistry writes to appsettings.json (SQLite migration) | TASK-007, TASK-009, TASK-012 | COVERED |
| InstructionService downcast `(PluginManager)pluginManager` | TASK-008 | COVERED |
| ProxyInstructions not integrated into InstructionService | TASK-008 | COVERED |
| Duplicate DI registrations (OpenCliPlugin.RegisterServices vs Program.cs) | TASK-010 | COVERED |
| SettingsService (new feature, DB-backed key-value) | TASK-011 | COVERED |
| DB seeding from appsettings.json on first run | TASK-012 | COVERED |
| Settings UI page | TASK-013 | COVERED |
| NavMenu missing Settings link | TASK-014 | COVERED |
| `RunCliAsync(string)` fragile shadow method | **NOT COVERED** | GAP |
| `CancellationToken.None` in 8 Blazor page async calls | **NOT COVERED** | GAP |
| Reflection in InstructionService.GetInstructionsFromPlugin | **PARTIAL** | GAP |

---

## Verification of Plan Accuracy

Before reporting gaps, I verified each plan's stated problem actually exists in the code.

### TASK-001: Port mismatch — CONFIRMED
`appsettings.json` line 30: `"BaseUrl": "http://localhost:5000"` — plan correctly identifies 5000 should be 5255.

### TASK-002: Bare catch in ProxyLoggingMiddleware — CONFIRMED
`ProxyLoggingMiddleware.cs` lines 136-139:
```csharp
catch
{
    // If response capture fails (e.g. stream disposed), don't crash
}
```
No logging. Plan correctly identifies this.

### TASK-003: Dead pages — CONFIRMED
Both files exist and serve no gateway purpose.

### TASK-004: Args validation — CONFIRMED
`RunCommandAsync` passes `request.Args` directly to CLI args with no validation beyond the Site and Command fields.

### TASK-005: lock/try formatting — CONFIRMED
`ProxyApiRegistry.cs` lines 79-80 have the bare `lock (_saveLock)\ntry` pattern without explicit braces around the try.

### TASK-006: Reflection for Status/Config — CONFIRMED
`PluginManager.cs:165-168` uses `plugin.GetType().GetProperty("Status")`.
`Program.cs:205-207` uses `BindingFlags.NonPublic` to read `Config` property.
`TestRunnerService.cs:161-168` uses reflection for TestName and Category.
`TestDiscoveryService.cs:176-185` uses reflection for all test metadata properties.

### TASK-008: Downcast in InstructionService — CONFIRMED
`InstructionService.cs:17`: `_pluginManager = (PluginManager)pluginManager;`

**Also confirmed:** `InstructionService.GetInstructionsFromPlugin` (line 76) uses reflection to call `GetInstructions()` — TASK-008 fixes the downcast and integrates ProxyInstructions but does NOT fix this remaining reflection call. After TASK-006 adds the non-generic `IPlugin` interface (which includes `GetInstructions()`), this reflection can be eliminated too. See Gap #3 below.

### TASK-010: Duplicate DI — CONFIRMED
`OpenCliPlugin.RegisterServices()` lines 35-38 registers `OpenCliService`, `DaemonManager`, and `AddHostedService`. Program.cs lines 53-59 registers the exact same services. Both exist.

---

## Gaps Found

### GAP-1: RunCliAsync(string) fragile shadow method — NOT COVERED

**File:** `src/ToolGateway.Plugins.OpenCli/OpenCliService.cs:390-395`

`RunCliAsync` splits a string arg on spaces then delegates to `RunCliStructuredAsync`. This is fragile — any arg containing a space (e.g. a path with spaces) will be split incorrectly. The method is marked `internal` and appears unused externally after other CLI methods were properly structured.

**Recommended action:** Verify if any callers remain; if not, delete it. If any remain, redirect them to `RunCliStructuredAsync` directly.

**Impact:** Low risk since args are currently simple, but it's a latent bug waiting to cause an injection-style misparse.

---

### GAP-2: CancellationToken.None in Blazor pages — NOT COVERED

**Files:**
- `Tests.razor:250, 293, 333`
- `Logs.razor:152, 203`
- `Setup.razor:189, 224, 259`
- `Plugins.razor:195`

8 async calls in Blazor Server pages use `CancellationToken.None` instead of a component-scoped CTS. When users navigate away, in-flight operations cannot be cancelled.

**Recommended action:** Add `@implements IDisposable`, create a `CancellationTokenSource _cts = new()` field, cancel and dispose it in `Dispose()`, and pass `_cts.Token` to all async calls in each affected page.

**Impact:** Medium — can cause ObjectDisposedException or wasted compute after navigation in busy scenarios.

---

### GAP-3: Reflection in InstructionService.GetInstructionsFromPlugin — PARTIAL

**File:** `src/ToolGateway.Host/Services/InstructionService.cs:74-82`

After TASK-006 adds the non-generic `IPlugin` interface (which includes `GetInstructions()`), the reflection call in `GetInstructionsFromPlugin` becomes unnecessary — it can be replaced with a direct interface call. TASK-006's verify checklist doesn't mention this, and TASK-008 only addresses the downcast and ProxyInstructions integration.

**Recommended action:** Either include this in TASK-006's scope (update InstructionService to use `IPlugin.GetInstructions()` directly) or add a small TASK-015 to clean it up after TASK-006 ships.

**Impact:** Low risk but creates inconsistency — the purpose of TASK-006 is to eliminate reflection, yet one reflection call in a directly related service would remain.

---

## Wave Structure Assessment

| Wave | Tasks | Assessment |
|------|-------|------------|
| Wave 1 | TASK-001 to TASK-008 | All independent, correct. TASK-006 is the most complex — must not break existing IPluginTest implementations. |
| Wave 2 | TASK-009 to TASK-012 | Dependencies are correct: TASK-009 depends on TASK-007 (DB setup) and TASK-005 (formatting fix merged in). TASK-012 correctly depends on both TASK-007 and TASK-009. |
| Wave 3 | TASK-013 to TASK-014 | Correct dependency chain: TASK-013 depends on TASK-009 + TASK-011, TASK-014 depends on TASK-013. |

**One dependency concern:** TASK-008 modifies `InstructionService` which stores `_pluginManager` as `PluginManager` concrete type. TASK-006 changes `GetPlugin(name)` return type from `object?` to `IPlugin?`. InstructionService calls `_pluginManager.GetPlugin(pluginName)` (line 47) and uses the result as `object plugin` in `GetInstructionsFromPlugin`. After TASK-006, that return type changes. TASK-008 and TASK-006 are both Wave 1 but their interaction on `InstructionService.GetPluginInstructions` needs to be resolved when both land. Whoever implements TASK-008 should coordinate with TASK-006 executor or TASK-008 should be sequenced after TASK-006 within Wave 1.

---

## Recommendations

| Priority | Action |
|----------|--------|
| HIGH | Add GAP-1 (RunCliAsync removal) — small, safe, prevents latent bug |
| HIGH | Add GAP-3 (InstructionService reflection cleanup post-TASK-006) — either fold into TASK-006 or add TASK-015 |
| MEDIUM | Add GAP-2 (CancellationToken.None in Blazor pages) — affects 4 pages, standard pattern |
| LOW | Note in TASK-006 + TASK-008 that they must coordinate on InstructionService.GetPluginInstructions |

---

*Plan audit complete.*
