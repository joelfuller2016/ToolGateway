# TASK-012: Add DB seeding from appsettings.json on first startup

## Status: COMPLETE

## Changes
Added idempotent DB seeding in Program.cs after EnsureCreatedAsync:

### Proxy API Settings Seeding
- Checks `!await db.ProxyApiSettings.AnyAsync()` (only seeds if table is empty)
- Reads `Proxy:Apis` section from appsettings.json via `ProxySettings` binding
- Maps each api config to `ProxyApiSettingEntity` (serializes DefaultHeaders as JSON)
- Logs count of seeded configurations

### Default App Settings Seeding
- Checks `!await db.AppSettings.AnyAsync()` (only seeds if table is empty)
- Seeds two default settings:
  - `Proxy:MaxLogEntries` = "1000" (category: Proxy)
  - `Proxy:MaxBodyLogSize` = "8192" (category: Proxy)

### Notes
- Used `seedApi` as loop variable to avoid conflict with later `var api = app.MapGroup("/api")`
- Seeding is fully idempotent — does nothing if tables already have data
- Added `using System.Text.Json` for JsonSerializer

## Files Modified
- `src/ToolGateway.Host/Program.cs` — seeding logic after EnsureCreatedAsync

## Verification
- First startup seeds ProxyApiSettings from appsettings.json Proxy:Apis section
- First startup seeds default AppSettings entries
- Seeding is idempotent — skips if tables already have data
- Seeding logs how many configs were seeded
