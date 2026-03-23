# Plan Summary

## What We'll Build
Fix all 9 code review issues, add SQLite-backed settings storage (replacing appsettings.json file-writes), and create a Blazor Settings management page. Uses EF Core 10 + IDbContextFactory pattern for thread-safe singleton access.

## Key Architecture Decisions
1. **EF Core + IDbContextFactory** (not raw SQLite or custom IConfiguration provider) — proven pattern for singleton services, per-operation context creation, no threading issues
2. **Write-through cache** — ProxyApiRegistry keeps its ConcurrentDictionary for fast reads, writes go to DB
3. **Non-generic IPlugin/IPluginTestBase interfaces** — eliminates all reflection in PluginManager and TestRunnerService
4. **First-run seeding** — DB auto-seeds from appsettings.json when tables are empty, idempotent after

## Wave Plan (14 tasks, 3 waves)

### Wave 1 — Bug Fixes + DB Foundation (8 tasks, parallel)
| Task | Description |
|------|-------------|
| TASK-001 | Fix port mismatch (5000→5255) |
| TASK-002 | Fix swallowed exception in middleware |
| TASK-003 | Remove Counter/Weather dead code |
| TASK-004 | Add Args validation in OpenCliService |
| TASK-005 | Fix lock/try formatting |
| TASK-006 | Non-generic IPlugin interface (eliminate reflection) |
| TASK-007 | EF Core SQLite DbContext + entities |
| TASK-008 | Fix InstructionService + integrate ProxyInstructions |

### Wave 2 — Settings Service + Migration (4 tasks, parallel)
| Task | Description |
|------|-------------|
| TASK-009 | Refactor ProxyApiRegistry to use SQLite |
| TASK-010 | Fix duplicate DI registrations |
| TASK-011 | SettingsService + API endpoints |
| TASK-012 | DB seeding from appsettings.json |

### Wave 3 — Settings UI (2 tasks)
| Task | Description |
|------|-------------|
| TASK-013 | Blazor Settings page (proxy config + app settings CRUD) |
| TASK-014 | Add Settings link to NavMenu |

## Top Risks
- Breaking existing proxy config during migration (mitigated by write-through cache + seeding)
- EF Core package version compatibility with .NET 10 (verified: v10.0.5 exists)
