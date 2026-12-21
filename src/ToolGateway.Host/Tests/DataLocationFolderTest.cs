using System.Diagnostics;
using Microsoft.Data.Sqlite;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;
using static ToolGateway.Host.Tests.DataLocationTestSupport;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Checks that <see cref="DataLocation.Resolve"/> creates the missing folders that hold the database, for
/// <c>Database:Path</c> (several levels deep) and for <c>HEYSTACK_DATA_DIR</c>, so that SQLite, which creates the
/// database file but not its folder, can then create the database there; and that a folder it cannot create stops
/// startup with an error naming the setting but not its value, in no inner exception either. When the host created no
/// folder for its database, every case failed.
/// </summary>
public sealed class DataLocationFolderTest : IPluginTest<ProxyGatewayMarker>
{
    public string TestName => "database-location-folder";
    public string Description => "Creates the database's missing folder for Database:Path and HEYSTACK_DATA_DIR, and stops startup when it cannot";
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
            var configured = Path.Combine(root, "setting", "nested", "deeper", "gateway.sqlite");
            var hubFolder = Path.Combine(root, "hub", "data");

            foreach (var (label, configuration, hub, expectedPath) in new (string, IConfiguration, string?, string)[]
                     {
                         ("Database:Path", WithPath(configured), null, configured),
                         ("HEYSTACK_DATA_DIR", Empty(), hubFolder, Path.Combine(hubFolder, DataLocation.DefaultFileName))
                     })
            {
                try
                {
                    var folder = Path.GetDirectoryName(expectedPath)!;
                    if (Directory.Exists(folder))
                        errors.Add($"{label}: {folder} existed before the test");

                    var location = DataLocation.Resolve(configuration, HubEnvironment(hub), contentRoot);
                    if (!string.Equals(location.DatabasePath, expectedPath, StringComparison.OrdinalIgnoreCase))
                    {
                        // Only ever open a database inside this test's own folder.
                        errors.Add($"{label}: the database is at {location.DatabasePath}, expected {expectedPath}");
                        continue;
                    }

                    if (!Directory.Exists(folder))
                    {
                        errors.Add($"{label}: the folder {folder} was not created");
                        continue;
                    }

                    // SQLite now creates the database in the new folder, as the host does on its first start.
                    using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = location.DatabasePath, Pooling = false }.ToString()))
                    {
                        connection.Open();
                        using var command = connection.CreateCommand();
                        command.CommandText = "CREATE TABLE Probe (Id INTEGER PRIMARY KEY)";
                        command.ExecuteNonQuery();
                    }

                    if (!File.Exists(location.DatabasePath))
                        errors.Add($"{label}: SQLite did not create the database in the new folder");
                }
                catch (Exception ex)
                {
                    errors.Add($"{label}: {ex.GetType().Name}: {ex.Message}");
                }
            }

            // A file where a folder belongs: the folder cannot be created, and startup stops naming the setting. The
            // error, its inner exceptions included, never repeats the configured value, which holds this marker.
            const string marker = "tg-hidden";
            var blocker = Path.Combine(root, $"{marker}-blocker");
            File.WriteAllText(blocker, "a file where a folder belongs");
            foreach (var (label, configuration, hub, expected) in new (string, IConfiguration, string?, string)[]
                     {
                         ("Database:Path under a file", WithPath(Path.Combine(blocker, "db", "gateway.sqlite")), null, DataLocation.PathSetting),
                         ("HEYSTACK_DATA_DIR under a file", Empty(), Path.Combine(blocker, "data"), DataLocation.HubDataFolderVariable)
                     })
            {
                try
                {
                    var location = DataLocation.Resolve(configuration, HubEnvironment(hub), contentRoot);
                    errors.Add($"{label}: accepted, database at {location.DatabasePath}");
                }
                catch (InvalidOperationException ex)
                {
                    if (!ex.Message.Contains("could not be created", StringComparison.Ordinal) || !ex.Message.Contains(expected, StringComparison.Ordinal))
                        errors.Add($"{label}: the error does not say the folder could not be created for {expected}: {ex.Message}");
                    if (ex.ToString().Contains(marker, StringComparison.Ordinal))
                        errors.Add($"{label}: the error or an inner exception repeats the configured path");
                }
                catch (Exception ex)
                {
                    errors.Add($"{label}: {ex.GetType().Name} instead of a startup error: {ex.Message}");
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
                ? "The database's missing folder is created for Database:Path and HEYSTACK_DATA_DIR, and one that cannot be created stops startup"
                : $"{errors.Count} folder check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors)));
    }
}
