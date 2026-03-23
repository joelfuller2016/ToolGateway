# Project Context
## Vision
ToolGateway is a modular API gateway wrapping external tools with a Blazor Server UI, generic plugin architecture, YARP reverse proxy, embedded test framework, and health checks. We are fixing code review issues and migrating settings from appsettings.json file-writes to a SQLite database with a UI management page.

## Tech Stack
- .NET 10 / C# / Blazor Server (interactive)
- YARP 2.3.0 (reverse proxy)
- CliWrap 3.10.0 (process execution)
- SQLite via EF Core (NEW — being added)
- Bootstrap CSS

## Project Structure
```
src/
  ToolGateway.Contracts/     — Interfaces, models, PluginBase<T>
  ToolGateway.Host/          — ASP.NET Core host, Blazor pages, services, embedded tests
  ToolGateway.Plugins.OpenCli/ — First plugin: OpenCLI browser automation
```

## Conventions
- Records for immutable models (CommandResponse, TestResult, PluginMetadata, etc.)
- ConcurrentDictionary for thread-safe registries
- IPlugin<TConfig> generic plugin contract with PluginBase<TConfig> abstract base
- Embedded test framework: IPluginTest<T> discovered via assembly scanning
- Blazor pages use @rendermode InteractiveServer
- Services registered as singletons
- appsettings.json for configuration (being migrated to DB for mutable settings)

## Key Files
- Program.cs — DI setup, middleware pipeline, all API route definitions
- Services/PluginManager.cs — Plugin registry and lifecycle
- Services/ProxyApiRegistry.cs — Proxy config storage (currently writes to appsettings.json)
- Services/ProxyLoggingMiddleware.cs — Request/response capture
- Services/ProxyLogService.cs — In-memory log storage
- Components/Pages/*.razor — Blazor UI pages
- Components/Layout/NavMenu.razor — Navigation

## Port Assignments
- ToolGateway: 5234
- Job Email Tracker: 5253
- Resume Builder: 5255
- ZeroRouter: 3000
