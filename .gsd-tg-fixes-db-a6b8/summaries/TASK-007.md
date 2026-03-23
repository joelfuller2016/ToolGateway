# TASK-007: Add EF Core SQLite — DbContext, entities, NuGet packages

## Status: COMPLETE

## Changes

### 1. Added NuGet packages to ToolGateway.Host.csproj
- `Microsoft.EntityFrameworkCore.Sqlite` Version="10.0.5"
- `Microsoft.EntityFrameworkCore.Design` Version="10.0.5" (PrivateAssets=all)

### 2. Created `Data/ProxyApiSettingEntity.cs`
Entity with: Id (PK auto), Name (unique index), BaseUrl, Description, Enabled, TimeoutSeconds, DefaultHeadersJson (serialized dictionary).

### 3. Created `Data/AppSettingEntity.cs`
Entity with: Key (PK), Value, Description, Category, LastModified.

### 4. Created `Data/ToolGatewayDbContext.cs`
- DbSet<ProxyApiSettingEntity> ProxyApiSettings
- DbSet<AppSettingEntity> AppSettings
- Name unique index on ProxyApiSettingEntity
- Key as primary key on AppSettingEntity

### 5. Updated Program.cs
- Added `using Microsoft.EntityFrameworkCore` and `using ToolGateway.Host.Data`
- Registered `AddDbContextFactory<ToolGatewayDbContext>` with SQLite connection string "Data Source=toolgateway.db"
- Added `EnsureCreatedAsync()` call after app.Build()

## Files Created
- `src/ToolGateway.Host/Data/ProxyApiSettingEntity.cs`
- `src/ToolGateway.Host/Data/AppSettingEntity.cs`
- `src/ToolGateway.Host/Data/ToolGatewayDbContext.cs`

## Files Modified
- `src/ToolGateway.Host/ToolGateway.Host.csproj` — added EF Core packages
- `src/ToolGateway.Host/Program.cs` — registered DbContextFactory, added EnsureCreatedAsync

## Verification
- EF Core SQLite packages present in csproj
- ToolGatewayDbContext has both DbSets
- ProxyApiSettingEntity.Name has unique index
- AppSettingEntity.Key is primary key
- AddDbContextFactory called in Program.cs
- EnsureCreatedAsync called at startup
