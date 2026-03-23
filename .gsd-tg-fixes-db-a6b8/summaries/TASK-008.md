# TASK-008: Fix InstructionService downcast + integrate ProxyInstructions

## Status: COMPLETE

## Changes

### 1. Fixed constructor downcast
Changed from:
```csharp
public InstructionService(IPluginManager pluginManager)
{
    _pluginManager = (PluginManager)pluginManager;
}
```
To:
```csharp
public InstructionService(PluginManager pluginManager)
{
    _pluginManager = pluginManager;
}
```
No more unsafe cast. Takes the concrete type directly since InstructionService is an internal Host service.

### 2. Integrated ProxyInstructions into GetAllInstructions
Added `all.AddRange(ProxyInstructions.GetAll())` after collecting plugin instructions.

### 3. Added "proxy" support in GetPluginInstructions
`GetPluginInstructions("proxy")` now returns proxy gateway instructions.

### 4. GetByCategory now includes proxy instructions
Since it calls GetAllInstructions, proxy instructions are automatically included.

### 5. Eliminated reflection in GetInstructionsFromPlugin
Since plugins now implement the non-generic `IPlugin` interface (from TASK-006), we call `plugin.GetInstructions()` directly instead of using reflection to find the method.

## Files Modified
- `src/ToolGateway.Host/Services/InstructionService.cs` — full rewrite

## Verification
- Constructor takes PluginManager directly, no cast
- GetAllInstructions includes proxy instructions
- GetPluginInstructions("proxy") returns proxy instructions
- GetByCategory includes proxy instructions
- No reflection used anywhere in InstructionService
