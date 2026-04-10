using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Data;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Tests LocalAppService CRUD operations against a real SQLite database.
/// Creates a temporary database, exercises add/get/update/delete, then cleans up.
/// </summary>
public sealed class LocalAppCrudTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IDbContextFactory<ToolGatewayDbContext> _dbFactory;

    public LocalAppCrudTest(IDbContextFactory<ToolGatewayDbContext> dbFactory) => _dbFactory = dbFactory;

    public string TestName => "local-app-crud";
    public string Description => "Tests add, get, update, set-enabled, delete cycle for LocalAppService";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "local-apps";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var logger = LoggerFactory.Create(_ => { }).CreateLogger<LocalAppService>();
        var svc = new LocalAppService(_dbFactory, logger);

        var testPath = $@"C:\__test_local_app_{Guid.NewGuid():N}__";

        try
        {
            // ADD
            var app = new LocalAppEntity
            {
                Name = "__test-app__",
                LocalPath = testPath,
                Description = "Test app for CRUD verification",
                AppType = "dotnet",
                LaunchCommand = "dotnet run",
                IsEnabled = true
            };

            var created = await svc.AddAsync(app, ct);
            if (created.Id == 0)
                errors.Add("AddAsync did not assign an Id");

            // GET by ID
            var fetched = await svc.GetByIdAsync(created.Id, ct);
            if (fetched is null)
                errors.Add("GetByIdAsync returned null for just-created app");
            else if (fetched.Name != "__test-app__")
                errors.Add($"Name mismatch: expected '__test-app__', got '{fetched.Name}'");

            // GET ALL
            var all = await svc.GetAllAsync(ct);
            if (!all.Any(a => a.LocalPath == testPath))
                errors.Add("GetAllAsync does not contain the test app");

            // UPDATE
            if (fetched is not null)
            {
                fetched.Description = "Updated description";
                await svc.UpdateAsync(fetched, ct);

                var updated = await svc.GetByIdAsync(fetched.Id, ct);
                if (updated?.Description != "Updated description")
                    errors.Add($"Update failed: description is '{updated?.Description}'");
            }

            // SET ENABLED
            await svc.SetEnabledAsync(created.Id, false, ct);
            var disabled = await svc.GetByIdAsync(created.Id, ct);
            if (disabled?.IsEnabled != false)
                errors.Add("SetEnabledAsync(false) did not disable the app");

            await svc.SetEnabledAsync(created.Id, true, ct);
            var enabled = await svc.GetByIdAsync(created.Id, ct);
            if (enabled?.IsEnabled != true)
                errors.Add("SetEnabledAsync(true) did not enable the app");

            // DELETE
            await svc.DeleteAsync(created.Id, ct);
            var deleted = await svc.GetByIdAsync(created.Id, ct);
            if (deleted is not null)
                errors.Add("DeleteAsync did not remove the app");
        }
        catch (Exception ex)
        {
            errors.Add($"Exception: {ex.Message}");

            // Cleanup attempt
            try
            {
                await using var db = _dbFactory.CreateDbContext();
                var orphan = await db.LocalApps.FirstOrDefaultAsync(a => a.LocalPath == testPath, ct);
                if (orphan is not null)
                {
                    db.LocalApps.Remove(orphan);
                    await db.SaveChangesAsync(ct);
                }
            }
            catch { /* best effort */ }
        }

        sw.Stop();

        if (errors.Count > 0)
        {
            return new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} CRUD error(s)", sw.Elapsed,
                string.Join("\n", errors));
        }

        return new TestResult(true, TestName, PluginName, Category,
            "LocalApp CRUD cycle passed: add → get → update → toggle → delete",
            sw.Elapsed, null);
    }
}
