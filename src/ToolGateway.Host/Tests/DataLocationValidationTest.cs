using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;
using static ToolGateway.Host.Tests.DataLocationTestSupport;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Checks that <see cref="DataLocation.Resolve"/> stops startup, rather than keep the database somewhere else, for every
/// setting it cannot use: a <c>Database:Path</c> that is empty (a JSON null included), whitespace, relative,
/// drive-relative, malformed (a control character on every platform), a list or an object, or that names a folder;
/// another key under <c>Database</c>, or one value for the whole section; and a <c>HEYSTACK_DATA_DIR</c> that is
/// relative, malformed or names a file. Each error names the setting without repeating its value, and a refused setting
/// creates nothing. When the host ignored both settings, none of these stopped startup.
/// </summary>
public sealed class DataLocationValidationTest : IPluginTest<ProxyGatewayMarker>
{
    // Part of every refused value, so a message that repeats the value is caught.
    private const string Marker = "tg-hidden";

    public string TestName => "database-location-validation";
    public string Description => "Refuses an empty, relative or malformed Database:Path, other Database keys, and a relative or malformed HEYSTACK_DATA_DIR at startup";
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
            var existingFolder = Directory.CreateDirectory(Path.Combine(root, $"{Marker}-folder")).FullName;
            var existingFile = Path.Combine(root, $"{Marker}-file.txt");
            File.WriteAllText(existingFile, "not a folder");
            var sep = Path.DirectorySeparatorChar;

            var cases = new List<(string Label, IConfiguration Configuration, string? Hub, string Expected)>
            {
                ("Database:Path empty", WithPath(""), null, "Database:Path is set but empty"),
                ("Database:Path JSON null", Json("""{"Database":{"Path":null}}"""), null, "Database:Path is set but empty"),
                ("Database:Path an empty list", Json("""{"Database":{"Path":[]}}"""), null, "Database:Path is set but empty"),
                ("Database:Path whitespace", WithPath(" \t "), null, "Database:Path is set but empty"),
                ("Database:Path relative", WithPath(Path.Combine("data", $"{Marker}.db")), null, "Database:Path must be an absolute file path"),
                ("Database:Path with a newline", WithPath(Path.Combine(root, $"{Marker}.db") + "\n"), null, "Database:Path is not a valid file path: it contains a control character"),
                // Control characters that Windows file names can hold are refused as well, on every platform.
                ("Database:Path with a DEL character", WithPath(Path.Combine(root, $"{Marker}\u007f.db")), null, "Database:Path is not a valid file path: it contains a control character"),
                ("Database:Path with a next-line character", WithPath(Path.Combine(root, $"{Marker}.db\u0085")), null, "Database:Path is not a valid file path: it contains a control character"),
                ("Database:Path ending in a separator", WithPath(Path.Combine(root, $"{Marker}-new") + sep), null, "Database:Path must name the database file, not a folder"),
                ("Database:Path ending in ..", WithPath(Path.Combine(root, $"{Marker}-new", "..")), null, "Database:Path must name the database file, not a folder"),
                ("Database:Path naming an existing folder", WithPath(existingFolder), null, "Database:Path names a folder"),
                ("Database:Path a list", DatabaseJson(new { Path = new[] { Path.Combine(root, $"{Marker}.db") } }), null, "Database:Path must be a single value"),
                ("Database:Path an object", DatabaseJson(new { Path = new { File = Path.Combine(root, $"{Marker}.db") } }), null, "Database:Path must be a single value"),
                ("one value for the Database section", Settings(DataLocation.SectionName, Path.Combine(root, $"{Marker}.db")), null, "Database is a single value rather than an object"),
                ("a misspelled Database key", DatabaseJson(new { Pth = Path.Combine(root, $"{Marker}.db") }), null, "Database:Pth is not a setting"),
                ("another key beside a valid Database:Path", DatabaseJson(new { Path = Path.Combine(root, "ok.db"), File = Marker }), null, "Database:File is not a setting"),
                ("HEYSTACK_DATA_DIR relative", Empty(), Path.Combine("data", Marker), "HEYSTACK_DATA_DIR must be an absolute folder path"),
                ("HEYSTACK_DATA_DIR whitespace", Empty(), "   ", "HEYSTACK_DATA_DIR must be an absolute folder path"),
                ("HEYSTACK_DATA_DIR with a control character", Empty(), Path.Combine(root, $"{Marker}\u0001"), "HEYSTACK_DATA_DIR is not a valid folder path: it contains a control character"),
                ("HEYSTACK_DATA_DIR with a C1 control character", Empty(), Path.Combine(root, $"{Marker}\u009b"), "HEYSTACK_DATA_DIR is not a valid folder path: it contains a control character"),
                ("HEYSTACK_DATA_DIR naming a file", Empty(), existingFile, "HEYSTACK_DATA_DIR names a file")
            };
            if (OperatingSystem.IsWindows())
            {
                cases.AddRange(
                [
                    ("Database:Path drive-relative", WithPath($"C:{Marker}.db"), null, "Database:Path must be an absolute file path"),
                    ("Database:Path rooted without a drive", WithPath($@"\{Marker}\gateway.db"), null, "Database:Path must be an absolute file path"),
                    ("Database:Path with a '|'", WithPath(Path.Combine(root, $"{Marker}|x.db")), null, "Database:Path is not a valid file path"),
                    ("Database:Path with a wildcard", WithPath(Path.Combine(root, $"{Marker}*.db")), null, "Database:Path is not a valid file path"),
                    ("Database:Path naming a stream", WithPath(Path.Combine(root, $"gateway.db:{Marker}")), null, "Database:Path is not a valid file path"),
                    ("Database:Path with a '<' in a folder name", WithPath(Path.Combine(root, $"{Marker}<", "gateway.db")), null, "Database:Path is not a valid file path"),
                    // A malformed name is refused even when a ".." after it would remove it from the resolved path.
                    ("Database:Path with a '*' name that .. removes", WithPath(Path.Combine(root, $"{Marker}*name", "..", "real.db")), null, "Database:Path is not a valid file path"),
                    ("HEYSTACK_DATA_DIR with a '?' name that .. removes", Empty(), Path.Combine(root, $"{Marker}?dir", "..", "data"), "HEYSTACK_DATA_DIR is not a valid folder path"),
                    ("HEYSTACK_DATA_DIR drive-relative", Empty(), $"C:{Marker}", "HEYSTACK_DATA_DIR must be an absolute folder path"),
                    ("HEYSTACK_DATA_DIR with a '?'", Empty(), Path.Combine(root, $"{Marker}?"), "HEYSTACK_DATA_DIR is not a valid folder path")
                ]);
            }

            var before = Listing(root);
            foreach (var (label, configuration, hub, expected) in cases)
            {
                try
                {
                    var location = DataLocation.Resolve(configuration, HubEnvironment(hub), contentRoot);
                    errors.Add($"{label}: accepted, database at {location.DatabasePath} ({location.Source})");
                }
                catch (InvalidOperationException ex)
                {
                    if (!ex.Message.Contains(expected, StringComparison.Ordinal))
                        errors.Add($"{label}: the error does not say '{expected}': {ex.Message}");
                    if (ex.Message.Contains(Marker, StringComparison.Ordinal))
                        errors.Add($"{label}: the error repeats the configured value: {ex.Message}");
                }
                catch (Exception ex)
                {
                    errors.Add($"{label}: {ex.GetType().Name} instead of a startup error: {ex.Message}");
                }

                if (Listing(root) != before)
                    errors.Add($"{label}: the refused setting created files or folders");
            }
        }
        finally
        {
            Delete(root);
        }

        sw.Stop();
        return Task.FromResult(new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0
                ? "Every unusable Database:Path, Database key and HEYSTACK_DATA_DIR stops startup with an error that names it"
                : $"{errors.Count} database location check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors)));
    }
}
