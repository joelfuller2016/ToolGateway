using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;
using static ToolGateway.Host.Tests.DataLocationTestSupport;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Checks the order in which <see cref="DataLocation.Resolve"/> chooses the database: <c>Database:Path</c>, then
/// toolgateway.db in <c>HEYSTACK_DATA_DIR</c> (the Heystack hub's data folder), then toolgateway.db in the content root.
/// A set <c>Database:Path</c> wins even over an unusable <c>HEYSTACK_DATA_DIR</c>, which it leaves unread; an empty
/// <c>HEYSTACK_DATA_DIR</c> and an empty <c>Database</c> section count as not set. When the database was always kept
/// in the content root, the cases with either setting failed.
/// </summary>
public sealed class DataLocationOrderTest : IPluginTest<ProxyGatewayMarker>
{
    public string TestName => "database-location-order";
    public string Description => "Keeps the database at Database:Path, else in HEYSTACK_DATA_DIR, else in the content root";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "gateway";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var root = NewRoot();
        try
        {
            var contentRoot = Directory.CreateDirectory(Path.Combine(root, "release")).FullName;
            var inContentRoot = Path.Combine(contentRoot, DataLocation.DefaultFileName);
            var hubFolder = Path.Combine(root, "hub-data");
            var inHubFolder = Path.Combine(hubFolder, DataLocation.DefaultFileName);
            var configured = Path.Combine(root, "configured", "gateway.sqlite");

            foreach (var (label, configuration, hub, expectedPath, expectedSource) in new (string, IConfiguration, string?, string, DataLocationSource)[]
                     {
                         ("Database:Path and HEYSTACK_DATA_DIR both set", WithPath(configured), hubFolder, configured, DataLocationSource.Setting),
                         ("Database:Path set and HEYSTACK_DATA_DIR relative", WithPath(configured), Path.Combine("relative", "data"), configured, DataLocationSource.Setting),
                         ("Database:Path with a .. segment", WithPath(Path.Combine(root, "configured", "..", "configured", "gateway.sqlite")), null, configured, DataLocationSource.Setting),
                         ("Database:Path with . and .. segments", WithPath(Path.Combine(root, "configured", ".", "sub", "..", "gateway.sqlite")), null, configured, DataLocationSource.Setting),
                         ("HEYSTACK_DATA_DIR with . and .. segments", Empty(), Path.Combine(root, "other", "..", "hub-data", "."), inHubFolder, DataLocationSource.HubDataFolder),
                         ("only HEYSTACK_DATA_DIR set", Empty(), hubFolder, inHubFolder, DataLocationSource.HubDataFolder),
                         ("HEYSTACK_DATA_DIR with a trailing separator", Empty(), hubFolder + Path.DirectorySeparatorChar, inHubFolder, DataLocationSource.HubDataFolder),
                         ("HEYSTACK_DATA_DIR empty", Empty(), "", inContentRoot, DataLocationSource.ContentRoot),
                         ("neither set", Empty(), null, inContentRoot, DataLocationSource.ContentRoot),
                         ("an empty Database section", Json("""{"Database":{}}"""), null, inContentRoot, DataLocationSource.ContentRoot),
                         ("Database: null", Json("""{"Database":null}"""), null, inContentRoot, DataLocationSource.ContentRoot)
                     })
            {
                try
                {
                    var location = DataLocation.Resolve(configuration, HubEnvironment(hub), contentRoot);
                    if (!string.Equals(location.DatabasePath, expectedPath, StringComparison.OrdinalIgnoreCase) || location.Source != expectedSource)
                        errors.Add($"{label}: got {location.DatabasePath} ({location.Source}), expected {expectedPath} ({expectedSource})");

                    var named = expectedSource switch
                    {
                        DataLocationSource.Setting => DataLocation.PathSetting,
                        DataLocationSource.HubDataFolder => DataLocation.HubDataFolderVariable,
                        _ => "content root"
                    };
                    if (!location.Description.Contains(named, StringComparison.Ordinal))
                        errors.Add($"{label}: the startup log's description '{location.Description}' does not name {named}");
                }
                catch (Exception ex)
                {
                    errors.Add($"{label}: {ex.GetType().Name}: {ex.Message}");
                }
            }
        }
        finally
        {
            Delete(root);
        }

        sw.Stop();
        return Task.FromResult(new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0
                ? "Database:Path wins, then HEYSTACK_DATA_DIR, then the content root; empty values count as not set"
                : $"{errors.Count} location(s) chosen wrongly",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors)));
    }
}
