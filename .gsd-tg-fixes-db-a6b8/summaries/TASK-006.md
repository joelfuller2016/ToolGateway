# TASK-006: Add non-generic IPlugin interface, eliminate reflection

## Status: COMPLETE

## Changes

### 1. Created non-generic `IPlugin` interface (in IPlugin.cs)
```csharp
public interface IPlugin
{
    PluginMetadata Metadata { get; }
    PluginStatus Status { get; }
    void RegisterRoutes(IEndpointRouteBuilder routes);
    IReadOnlyList<PluginInstruction> GetInstructions();
}
```
`IPlugin<TConfig>` now extends `IPlugin`.

### 2. Created `IPluginTestBase` interface (in IPluginTest.cs)
```csharp
public interface IPluginTestBase
{
    string TestName { get; }
    string Description { get; }
    TestCategory Category { get; }
    string PluginName { get; }
    Task<TestResult> RunAsync(CancellationToken ct);
}
```
`IPluginTest<TPlugin>` now extends `IPluginTestBase`.

### 3. Updated `PluginBase<TConfig>`
No code changes needed — it already implements all the members that `IPlugin` requires through `IPlugin<TConfig>`.

### 4. Refactored `PluginManager`
- `PluginRegistration.Plugin` changed from `object` to `IPlugin`
- `GetPlugin(name)` returns `IPlugin?` instead of `object?`
- `GetStatusFromPlugin()` eliminated — uses `plugin.Status` directly (zero reflection)
- `GetAllPluginInstances()` returns `IEnumerable<IPlugin>`
- `IPluginManager.GetPlugin(name)` returns `IPlugin?`

### 5. Refactored `TestRunnerService`
- `ExecuteTestSafe` takes `IPluginTestBase` instead of `object`
- `RunTestAsync` uses `t.TestName` directly instead of reflection `GetTestName()`
- Removed `GetTestName()` and `GetTestCategory()` reflection helper methods
- `RunAsync` called directly via interface — no reflection at all

### 6. Refactored `TestDiscoveryService`
- `_testInstances` changed from `ConcurrentDictionary<string, List<object>>` to `ConcurrentDictionary<string, List<IPluginTestBase>>`
- `GetTestInstancesForPlugin` returns `IReadOnlyList<IPluginTestBase>`
- `GetAllTestInstances` returns `IReadOnlyList<(string, IPluginTestBase)>`
- Assembly scanning uses `IPluginTestBase` cast instead of reflection for property reads

## Files Modified
- `src/ToolGateway.Contracts/IPlugin.cs` — added non-generic IPlugin, made IPlugin<T> extend it
- `src/ToolGateway.Contracts/IPluginTest.cs` — added IPluginTestBase, made IPluginTest<T> extend it
- `src/ToolGateway.Contracts/PluginBase.cs` — no code change (inherits correctly)
- `src/ToolGateway.Contracts/IPluginManager.cs` — GetPlugin returns IPlugin? not object?
- `src/ToolGateway.Host/Services/PluginManager.cs` — zero reflection, IPlugin throughout
- `src/ToolGateway.Host/Services/TestRunnerService.cs` — zero reflection, IPluginTestBase throughout
- `src/ToolGateway.Host/Services/TestDiscoveryService.cs` — IPluginTestBase storage

## Verification
- Zero `GetProperty` or `GetMethod` reflection calls in PluginManager
- Zero reflection calls in TestRunnerService
- TestDiscoveryService still uses reflection only for assembly scanning (unavoidable), but property reads use IPluginTestBase
- Existing IPluginTest<T> implementations (15 test classes) compile without changes since IPluginTest<T> extends IPluginTestBase
