using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Data;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Tests that AddRangeAsync correctly deduplicates by LocalPath,
/// skipping apps whose path already exists in the database.
/// </summary>
public sealed class LocalAppAddRangeDedupeTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IDbContextFactory<ToolGatewayDbContext> _dbFactory;

    public LocalAppAddRangeDedupeTest(IDbContextFactory<ToolGatewayDbContext> dbFactory) => _dbFactory = dbFactory;

    public string TestName => "local-app-addrange-dedupe";
    public string Description => "Tests AddRangeAsync skips apps with duplicate LocalPath";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "local-apps";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var logger = LoggerFactory.Create(_ => { }).CreateLogger<LocalAppService>();
        var svc = new LocalAppService(_dbFactory, logger);

        var testPath1 = $@"C:\__test_dedupe_1_{Guid.NewGuid():N}__";
        var testPath2 = $@"C:\__test_dedupe_2_{Guid.NewGuid():N}__";

        try
        {
            // Add first app directly
            await svc.AddAsync(new LocalAppEntity
            {
                Name = "existing-app",
                LocalPath = testPath1,
                AppType = "node"
            }, ct);

            // AddRange with one duplicate path and one new
            var batch = new[]
            {
                new LocalAppEntity { Name = "dupe-app", LocalPath = testPath1, AppType = "node" },
                new LocalAppEntity { Name = "new-app", LocalPath = testPath2, AppType = "python" }
            };

            await svc.AddRangeAsync(batch, ct);

            var all = await svc.GetAllAsync(ct);
            var testApps = all.Where(a => a.LocalPath == testPath1 || a.LocalPath == testPath2).ToList();

            // Should have exactly 2 entries total (1 existing + 1 new), not 3
            if (testApps.Count != 2)
                errors.Add($"Expected 2 apps, got {testApps.Count} (dedup failed)");

            // The duplicate should NOT have been added
            var path1Apps = testApps.Where(a => a.LocalPath == testPath1).ToList();
            if (path1Apps.Count != 1)
                errors.Add($"Expected 1 app for path1, got {path1Apps.Count}");

            // The original name should be preserved (not overwritten by duplicate)
            if (path1Apps.FirstOrDefault()?.Name != "existing-app")
                errors.Add($"Duplicate overwrote original app name: '{path1Apps.FirstOrDefault()?.Name}'");
        }
        catch (Exception ex)
        {
            errors.Add($"Exception: {ex.Message}");
        }
        finally
        {
            // Cleanup
            try
            {
                await using var db = _dbFactory.CreateDbContext();
                var orphans = await db.LocalApps
                    .Where(a => a.LocalPath == testPath1 || a.LocalPath == testPath2)
                    .ToListAsync(ct);
                db.LocalApps.RemoveRange(orphans);
                await db.SaveChangesAsync(ct);
            }
            catch { /* best effort */ }
        }

        sw.Stop();

        if (errors.Count > 0)
        {
            return new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} dedup error(s)", sw.Elapsed,
                string.Join("\n", errors));
        }

        return new TestResult(true, TestName, PluginName, Category,
            "AddRangeAsync correctly deduplicates by LocalPath",
            sw.Elapsed, null);
    }
}
