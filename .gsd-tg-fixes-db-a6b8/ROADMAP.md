# Roadmap
## Session: tg-fixes-db-a6b8

## Wave 1 (parallel): TASK-001 through TASK-008
  No dependencies. Bug fixes + DB foundation.
  - TASK-001: Fix appsettings.json port mismatch (resume-builder 5000→5255)
  - TASK-002: Fix swallowed exception in ProxyLoggingMiddleware
  - TASK-003: Remove Counter.razor and Weather.razor dead code
  - TASK-004: Add request.Args validation in OpenCliService
  - TASK-005: Fix lock/try formatting in ProxyApiRegistry.SaveToSettings
  - TASK-006: Add non-generic IPlugin interface, eliminate reflection in PluginManager + TestRunnerService
  - TASK-007: Add EF Core SQLite — DbContext, entities, NuGet packages, migration
  - TASK-008: Fix InstructionService downcast + integrate ProxyInstructions

## Wave 2 (parallel): TASK-009 through TASK-012
  Depends on Wave 1 (needs IPlugin interface + DB schema).
  - TASK-009: Refactor ProxyApiRegistry to use SQLite via IDbContextFactory
  - TASK-010: Fix duplicate DI — wire OpenCliPlugin.RegisterServices properly
  - TASK-011: Add AppSetting entity + SettingsService for general key-value settings
  - TASK-012: Add DB seeding from appsettings.json on first startup

## Wave 3 (parallel): TASK-013, TASK-014
  Depends on Wave 2 (needs working DB + settings service).
  - TASK-013: Create Blazor Settings UI page (/settings)
  - TASK-014: Update NavMenu.razor — add Settings link, remove dead references

## Total: 14 tasks across 3 waves
