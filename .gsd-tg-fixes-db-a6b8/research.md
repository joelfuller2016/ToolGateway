# EF Core SQLite Settings Storage — Research Findings

## Context

ToolGateway is a .NET 10 Blazor Server app. `ProxyApiRegistry` is registered as a **singleton** and currently persists settings by writing directly to `appsettings.json`. The goal is to replace that with a SQLite-backed store and a Blazor admin UI for CRUD.

---

## Recommended Approach

**Use EF Core 10 + SQLite with `IDbContextFactory<T>` (singleton factory, per-operation context creation).**

Do NOT use a custom `IConfiguration` provider backed by EF Core. That pattern is complex, has ordering issues at startup (DB isn't available when config loads), and is unnecessary here. A `SettingsService` that wraps an `IDbContextFactory` is the right pattern — simpler, more maintainable, and testable.

Do NOT use raw SQLite (Microsoft.Data.Sqlite) or Dapper unless there is a strong reason to avoid EF Core — there isn't one here given the small schema.

---

## NuGet Packages

Add to `ToolGateway.Host.csproj`:

```xml
<!-- EF Core SQLite provider (includes Microsoft.EntityFrameworkCore transitively) -->
<PackageReference Include="Microsoft.EntityFrameworkCore.Sqlite" Version="10.0.5" />

<!-- Design-time tools for dotnet-ef migrations CLI -->
<PackageReference Include="Microsoft.EntityFrameworkCore.Design" Version="10.0.5">
  <PrivateAssets>all</PrivateAssets>
  <IncludeAssets>runtime; build; native; contentfiles; analyzers</IncludeAssets>
</PackageReference>

<!-- Optional: only needed if running migrations via Package Manager Console in VS -->
<!-- <PackageReference Include="Microsoft.EntityFrameworkCore.Tools" Version="10.0.5" /> -->
```

Keep all EF Core package versions **identical**. Mixing versions causes subtle runtime failures.

Install the `dotnet-ef` CLI tool if not already installed:
```bash
dotnet tool install --global dotnet-ef
```

---

## DbContext Design Pattern

### Entity

```csharp
// Models/ProxyApiSetting.cs
namespace ToolGateway.Host.Data;

public class ProxyApiSetting
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool Enabled { get; set; } = true;
    public int TimeoutSeconds { get; set; } = 30;
    // Store as JSON string — simplest for a small header dict
    public string DefaultHeadersJson { get; set; } = "{}";
}
```

Storing `DefaultHeaders` as a JSON column (string) keeps the schema flat. EF Core 8+ supports `OwnsMany` for this but JSON column is simpler for SQLite.

### DbContext

```csharp
// Data/ToolGatewayDbContext.cs
using Microsoft.EntityFrameworkCore;

namespace ToolGateway.Host.Data;

public class ToolGatewayDbContext(DbContextOptions<ToolGatewayDbContext> options)
    : DbContext(options)
{
    public DbSet<ProxyApiSetting> ProxyApiSettings => Set<ProxyApiSetting>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ProxyApiSetting>(b =>
        {
            b.HasKey(e => e.Id);
            b.HasIndex(e => e.Name).IsUnique();
            b.Property(e => e.Name).HasMaxLength(200).IsRequired();
            b.Property(e => e.BaseUrl).HasMaxLength(2000).IsRequired();
        });
    }
}
```

### Design-Time Factory (for `dotnet ef migrations add`)

```csharp
// Data/ToolGatewayDbContextFactory.cs
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ToolGateway.Host.Data;

public class ToolGatewayDbContextFactory : IDesignTimeDbContextFactory<ToolGatewayDbContext>
{
    public ToolGatewayDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<ToolGatewayDbContext>()
            .UseSqlite("Data Source=toolgateway.db")
            .Options;
        return new ToolGatewayDbContext(options);
    }
}
```

This is needed so `dotnet ef` can create/apply migrations without running the full app host.

---

## DI Registration in Program.cs

```csharp
// Connection string from appsettings.json (or hardcoded for simplicity)
var dbPath = Path.Combine(builder.Environment.ContentRootPath, "toolgateway.db");
builder.Services.AddDbContextFactory<ToolGatewayDbContext>(options =>
    options.UseSqlite($"Data Source={dbPath}"));
```

**Why `AddDbContextFactory` (not `AddDbContext`)?**

`ProxyApiRegistry` is a **singleton**. A scoped `DbContext` cannot be injected into a singleton — the DI container will throw at startup, or silently use a disposed context at runtime.

`AddDbContextFactory` registers the factory as a **singleton**. The factory itself is thread-safe. Each call to `factory.CreateDbContext()` produces a **new, independent DbContext instance** that you own and must dispose. This is the Microsoft-recommended pattern for Blazor Server and singleton services.

```csharp
// Example usage in a singleton service
public class ProxyApiRegistry
{
    private readonly IDbContextFactory<ToolGatewayDbContext> _dbFactory;

    public ProxyApiRegistry(IDbContextFactory<ToolGatewayDbContext> dbFactory, ...)
    {
        _dbFactory = dbFactory;
    }

    public async Task<List<ProxyApiSetting>> GetAllAsync()
    {
        using var db = _dbFactory.CreateDbContext();   // fresh context, disposed after use
        return await db.ProxyApiSettings.OrderBy(a => a.Name).ToListAsync();
    }

    public async Task AddOrUpdateAsync(ProxyApiConfig config)
    {
        using var db = _dbFactory.CreateDbContext();
        var existing = await db.ProxyApiSettings
            .FirstOrDefaultAsync(a => a.Name == config.Name);
        if (existing is null)
            db.ProxyApiSettings.Add(Map(config));
        else
            Map(config, existing);
        await db.SaveChangesAsync();
        OnConfigChanged?.Invoke();
    }
}
```

**Do NOT** share a single `DbContext` instance across operations in a singleton — EF Core is not thread-safe and will throw `InvalidOperationException` under concurrent access.

### Pooled factory (optional optimization)

For higher throughput, `AddPooledDbContextFactory` reuses context instances from a pool after resetting their state. The API is identical from the consumer's perspective. For a settings store with low write frequency, regular `AddDbContextFactory` is sufficient.

---

## Migration and Seeding Strategy

### Step 1 — Create migration

```bash
cd src/ToolGateway.Host
dotnet ef migrations add InitialCreate --output-dir Data/Migrations
```

### Step 2 — Apply migration + seed on startup

Run at app startup (after `builder.Build()`, before `app.Run()`):

```csharp
// Apply migrations and seed from appsettings.json on first run
using (var scope = app.Services.CreateScope())
{
    var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ToolGatewayDbContext>>();
    using var db = factory.CreateDbContext();

    // Creates DB file and applies any pending migrations
    await db.Database.MigrateAsync();

    // Seed from appsettings.json if table is empty (one-time migration)
    if (!await db.ProxyApiSettings.AnyAsync())
    {
        var settings = new ProxySettings();
        app.Configuration.GetSection("Proxy").Bind(settings);
        foreach (var api in settings.Apis.Where(a =>
            !string.IsNullOrWhiteSpace(a.Name) && !string.IsNullOrWhiteSpace(a.BaseUrl)))
        {
            db.ProxyApiSettings.Add(new ProxyApiSetting
            {
                Name = api.Name,
                BaseUrl = api.BaseUrl,
                Description = api.Description,
                Enabled = api.Enabled,
                TimeoutSeconds = Math.Clamp(api.TimeoutSeconds, 1, 300),
                DefaultHeadersJson = JsonSerializer.Serialize(api.DefaultHeaders)
            });
        }
        await db.SaveChangesAsync();
    }
}
```

The `if (!AnyAsync())` guard ensures seeding only runs once. Subsequent app restarts are idempotent — `MigrateAsync()` is also a no-op if the DB is already up to date.

---

## Thread-Safety for Singleton ProxyApiRegistry

The current `ProxyApiRegistry` uses `ConcurrentDictionary` as an in-memory cache and `lock (_saveLock)` for file writes. With SQLite the approach changes:

| Concern | Solution |
|---------|----------|
| Concurrent reads | SQLite handles read concurrency natively; EF context-per-operation is safe |
| Concurrent writes | SQLite's WAL journal mode allows one writer + multiple readers; at this scale, async/await serializes writes naturally |
| In-memory cache | Keep `ConcurrentDictionary` as a write-through cache — read from it (fast), write to DB then update cache |
| Blazor SignalR threads | Per-operation `CreateDbContext()` means no shared context state between concurrent component renders |

**Recommended pattern: write-through cache**

```csharp
// On startup: load DB → populate ConcurrentDictionary
// On AddOrUpdate/Remove: update DB first, then update ConcurrentDictionary
// On GetAll/GetApi: read from ConcurrentDictionary (no DB hit)
```

This preserves the existing zero-latency read path while making writes durable.

---

## Blazor Settings Admin Page Pattern

For the Blazor CRUD page:

- Inject `IDbContextFactory<ToolGatewayDbContext>` directly into the Razor component (preferred over injecting `ProxyApiRegistry` for UI reads, since the component has a scoped lifetime)
- Or inject `ProxyApiRegistry` which already owns the cache — simpler if the service handles all persistence

Minimal Razor pattern:

```razor
@inject IDbContextFactory<ToolGatewayDbContext> DbFactory

@code {
    private List<ProxyApiSetting> _settings = [];

    protected override async Task OnInitializedAsync()
    {
        using var db = DbFactory.CreateDbContext();
        _settings = await db.ProxyApiSettings.OrderBy(s => s.Name).ToListAsync();
    }

    private async Task SaveAsync(ProxyApiSetting setting)
    {
        using var db = DbFactory.CreateDbContext();
        db.Update(setting);
        await db.SaveChangesAsync();
        // refresh list
        await OnInitializedAsync();
    }
}
```

Since `AddDbContextFactory` registers the factory as a singleton, it is safe to inject into both Razor components (scoped) and singleton services.

---

## Key Decisions Summary

| Question | Answer |
|----------|--------|
| EF Core vs raw SQLite vs Dapper | **EF Core** — typed, migrations, LINQ, minimal boilerplate |
| `AddDbContext` vs `AddDbContextFactory` | **`AddDbContextFactory`** — required for singleton injection and Blazor Server thread safety |
| Pooled factory? | Not needed for a settings store; use if performance profiling shows context creation overhead |
| Custom `IConfiguration` provider? | **No** — use a `SettingsService`/`ProxyApiRegistry` wrapping the factory instead |
| Migration tool | `dotnet ef` CLI with `IDesignTimeDbContextFactory` in the Host project |
| Seeding strategy | `MigrateAsync()` + `if (!AnyAsync())` guard at app startup, reads existing `appsettings.json` data once |
| Thread-safety in singleton | Per-operation `CreateDbContext()` + write-through `ConcurrentDictionary` cache |
| DB file location | `ContentRootPath/toolgateway.db` — stays with the app, easy to volume-mount in Docker |

---

## Sources

- [ASP.NET Core Blazor with EF Core (Microsoft Docs, .NET 10)](https://learn.microsoft.com/en-us/aspnet/core/blazor/blazor-ef-core?view=aspnetcore-10.0)
- [DbContext Lifetime, Configuration, and Initialization (EF Core Docs)](https://learn.microsoft.com/en-us/ef/core/dbcontext-configuration/)
- [NuGet: Microsoft.EntityFrameworkCore.Sqlite 10.0.5](https://www.nuget.org/packages/microsoft.entityframeworkcore.sqlite)
- [NuGet: Microsoft.EntityFrameworkCore.Tools 10.0.5](https://www.nuget.org/packages/Microsoft.EntityFrameworkCore.Tools)
- [How to use DbContextFactory in Blazor (Andrew Halil, 2025)](https://andrewhalil.com/2025/06/05/how-to-use-dbcontextfactory-to-safely-create-data-contexts-in-asp-net-core-blazor-applications/)
- [EF Core Multi-tenancy and Blazor Server factory lifetimes](https://github.com/dotnet/entityframework.docs/blob/main/entity-framework/core/miscellaneous/multitenancy.md)
- [Write a Custom Configuration Provider backed by a Database (2025)](https://gavilan.blog/2025/03/29/write-a-custom-configuration-provider-that-connects-to-a-database-asp-net-core/)
