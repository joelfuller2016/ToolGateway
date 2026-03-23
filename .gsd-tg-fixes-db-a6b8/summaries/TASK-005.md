# TASK-005: Fix lock/try formatting in ProxyApiRegistry.SaveToSettings

## Status: COMPLETE

## Changes
Reformatted `SaveToSettings()` from the misleading:
```csharp
lock (_saveLock)
try
{
    ...
}
catch (...)
{
    ...
}
```

To the standard nested pattern:
```csharp
lock (_saveLock)
{
    try
    {
        ...
    }
    catch (...)
    {
        ...
    }
}
```

All code within the try block was re-indented to match the new nesting level.

## Files Modified
- `src/ToolGateway.Host/Services/ProxyApiRegistry.cs` — reformatted SaveToSettings lock/try block

## Verification
- lock and try are clearly nested with standard C# formatting
- All code properly indented at the correct depth
- No behavioral change — purely formatting fix
