# TASK-009: Refactor ProxyApiRegistry to use SQLite

## Status: COMPLETE

## Changes
Complete rewrite of ProxyApiRegistry to use SQLite via IDbContextFactory instead of appsettings.json file I/O.

### Removed
- `IConfiguration _configuration` dependency
- `IWebHostEnvironment env` dependency
- `_settingsPath` field
- `_saveLock` object
- `SaveToSettings()` method (entire appsettings.json file write logic)
- `LoadFromConfiguration()` method

### Added
- `IDbContextFactory<ToolGatewayDbContext> _dbFactory` injection
- `LoadFromDatabase()` — reads all ProxyApiSettingEntity records, maps to ProxyApiConfig, populates cache
- `MapToConfig()` — maps entity to config (deserializes DefaultHeadersJson)
- `MapToEntity()` — maps config to entity (serializes DefaultHeaders)

### Modified
- `AddOrUpdate()` — now persists to SQLite (upsert), then updates cache
- `Remove()` — now deletes from SQLite, then removes from cache
- `GetApi()`/`GetAll()` — unchanged (read from cache)

### Program.cs
- `proxyRegistry.LoadFromConfiguration()` changed to `proxyRegistry.LoadFromDatabase()`
- ProxyApiRegistry no longer requires `IConfiguration` or `IWebHostEnvironment` — DI resolves `IDbContextFactory` automatically

## Files Modified
- `src/ToolGateway.Host/Services/ProxyApiRegistry.cs` — full rewrite
- `src/ToolGateway.Host/Program.cs` — LoadFromDatabase call

## Verification
- SaveToSettings method eliminated — zero file writes to appsettings.json
- IDbContextFactory injected in constructor
- AddOrUpdate persists to SQLite
- Remove deletes from SQLite
- LoadFromDatabase populates cache from DB
- ConcurrentDictionary cache still provides fast reads
