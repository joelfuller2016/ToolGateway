# TASK-011: Add SettingsService for general key-value settings

## Status: COMPLETE

## Changes

### Created SettingsService.cs
Full CRUD service for AppSettingEntity records in SQLite:
- `GetAsync(key)` — single setting by key
- `GetAllAsync(category?)` — all settings, optional category filter
- `GetCategoriesAsync()` — distinct categories
- `SetAsync(key, value, description?, category)` — upsert
- `DeleteAsync(key)` — delete by key
- `GetCategoryAsDictAsync(category)` — category as key-value dictionary

All methods use `IDbContextFactory<ToolGatewayDbContext>` pattern (CreateDbContext + dispose).

### Program.cs
- Registered `builder.Services.AddSingleton<SettingsService>()`
- Added 5 API endpoints:
  - `GET /api/settings?category=X` — list all (optionally filtered)
  - `GET /api/settings/categories` — distinct categories
  - `GET /api/settings/{key}` — single setting
  - `POST /api/settings` — upsert setting
  - `DELETE /api/settings/{key}` — delete setting

## Files Created
- `src/ToolGateway.Host/Services/SettingsService.cs`

## Files Modified
- `src/ToolGateway.Host/Program.cs` — service registration + API endpoints

## Verification
- SettingsService has Get, GetAll, Set, Delete, GetCategories methods
- All methods use IDbContextFactory pattern
- API endpoints registered for GET/POST/DELETE /api/settings
- GET /api/settings/categories returns distinct categories
