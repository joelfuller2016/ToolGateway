# TASK-010: Fix duplicate DI — wire OpenCliPlugin.RegisterServices

## Status: COMPLETE

## Changes

### OpenCliPlugin.cs
Made `RegisterServices()` a documented no-op with explanation:
```csharp
public override void RegisterServices(IServiceCollection services)
{
    // No-op: OpenCliService, DaemonManager, and HostedService are registered
    // in Program.cs before Build(). See the "OpenCLI plugin services" section.
}
```

### Program.cs
Updated the OpenCLI section comment to explain why services are registered there:
```
// OpenCLI plugin services (registered here instead of OpenCliPlugin.RegisterServices
// because DI registration must happen before Build())
```

## Files Modified
- `src/ToolGateway.Plugins.OpenCli/OpenCliPlugin.cs` — RegisterServices body emptied with comment
- `src/ToolGateway.Host/Program.cs` — section comment updated

## Verification
- OpenCliPlugin.RegisterServices body is empty with explanatory comment
- Program.cs has comment explaining why services are registered there
- No duplicate AddSingleton calls for OpenCliService or DaemonManager
