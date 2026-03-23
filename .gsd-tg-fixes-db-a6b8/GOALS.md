# Workshop Goals
## Source: Fix code review issues + move settings to database + settings UI page
## Defined: 2026-03-22
## Status: PENDING

### Goals
| ID | Goal | Test Command/Check | Metric | Status |
|----|------|--------------------|--------|--------|
| GOAL-1 | All 9 code review bugs fixed (port mismatch, duplicate DI, swallowed exceptions, reflection elimination, dead code removal, lock/try formatting, InstructionService downcast, arg validation, ProxyInstructions integration) | Build succeeds with zero warnings related to these issues | `dotnet build` exits 0 | PENDING |
| GOAL-2 | SQLite database stores proxy API configurations (replacing appsettings.json file writes) | ProxyApiRegistry reads/writes from SQLite instead of JSON file | DB file exists, CRUD operations persist across restart | PENDING |
| GOAL-3 | Settings API endpoints work (GET/POST/PUT/DELETE for proxy configs + app settings) | API returns correct data from DB | `curl localhost:5234/api/settings` returns 200 | PENDING |
| GOAL-4 | Blazor Settings UI page allows viewing and editing all configurable settings | Settings page renders, forms save to DB | Navigate to /settings, edit a value, verify it persists | PENDING |
| GOAL-5 | Non-generic IPlugin interface eliminates reflection in PluginManager and TestRunnerService | No GetProperty/GetMethod reflection calls for Status or RunAsync | Grep for reflection patterns returns 0 matches in those files | PENDING |
| GOAL-6 | Counter.razor and Weather.razor removed | Files don't exist | `test ! -f Counter.razor && test ! -f Weather.razor` | PENDING |
| GOAL-7 | Application builds and starts successfully with all changes | `dotnet build` and `dotnet run` work | Exit code 0 | PENDING |

### Verification History
(Appended after each verification loop)
