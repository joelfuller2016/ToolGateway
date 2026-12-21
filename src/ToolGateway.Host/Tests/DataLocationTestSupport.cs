using System.Text;
using System.Text.Json;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Configurations, environments and scratch folders for the <see cref="DataLocation"/> tests. Nothing here reads the
/// process environment or the host's configuration, so the tests never see or change the running host's settings.
/// </summary>
internal static class DataLocationTestSupport
{
    /// <summary>A configuration with no settings.</summary>
    public static IConfiguration Empty() => new ConfigurationBuilder().Build();

    /// <summary>A configuration with one setting.</summary>
    public static IConfiguration Settings(string key, string? value) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build();

    /// <summary>A configuration with <c>Database:Path</c> set to <paramref name="path"/>.</summary>
    public static IConfiguration WithPath(string path) => Settings(DataLocation.PathSetting, path);

    /// <summary>A configuration read from JSON, as appsettings.json is, so nulls, lists and objects keep their JSON meaning.</summary>
    public static IConfiguration Json(string json) =>
        new ConfigurationBuilder().AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json))).Build();

    /// <summary>A JSON configuration whose <c>Database</c> section is <paramref name="database"/>, serialized.</summary>
    public static IConfiguration DatabaseJson(object? database) => Json(JsonSerializer.Serialize(new { Database = database }));

    /// <summary>An environment in which only <c>HEYSTACK_DATA_DIR</c> is set, to <paramref name="hubFolder"/> (null: not set).</summary>
    public static Func<string, string?> HubEnvironment(string? hubFolder) =>
        name => name == DataLocation.HubDataFolderVariable ? hubFolder : null;

    /// <summary>Creates an empty folder of the test's own under the temp folder.</summary>
    public static string NewRoot() =>
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"tg-data-location-{Guid.NewGuid():N}")).FullName;

    /// <summary>Every file and folder under <paramref name="root"/>, to show that a refused setting created nothing.</summary>
    public static string Listing(string root) =>
        string.Join("\n", Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));

    /// <summary>Removes a test's folder; best effort, as in the other tests that use temp folders.</summary>
    public static void Delete(string root)
    {
        try { Directory.Delete(root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
