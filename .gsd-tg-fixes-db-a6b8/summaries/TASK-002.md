# TASK-002: Fix swallowed exception in ProxyLoggingMiddleware

## Status: COMPLETE

## Changes
Replaced the bare `catch {}` block at line 136 with a properly logging catch:

```csharp
catch (Exception ex)
{
    _logger.LogWarning(ex, "Failed to capture proxy response body for logging");
}
```

This ensures failures during response body copy (CopyToAsync) are visible in logs while still not crashing the middleware pipeline.

## Files Modified
- `src/ToolGateway.Host/Services/ProxyLoggingMiddleware.cs` — replaced bare catch with logging catch

## Verification
- No bare `catch {}` blocks remain in ProxyLoggingMiddleware.cs
- Exception is logged at Warning level with full stack trace via `_logger.LogWarning`
