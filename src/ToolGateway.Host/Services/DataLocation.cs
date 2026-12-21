namespace ToolGateway.Host.Services;

/// <summary>Which rule of <see cref="DataLocation.Resolve"/> chose where the database is kept.</summary>
public enum DataLocationSource
{
    /// <summary>The <c>Database:Path</c> setting.</summary>
    Setting,

    /// <summary><c>HEYSTACK_DATA_DIR</c>, the data folder the Heystack hub gives each app.</summary>
    HubDataFolder,

    /// <summary>The content root, where the database was kept before either of the others existed.</summary>
    ContentRoot
}

/// <summary>
/// Where the single-user host keeps its SQLite database, which holds all the state the host writes for itself:
/// settings, proxy connections, local apps, and the SelfImprover's memory, skills, research cache and logs. SQLite
/// keeps its <c>-wal</c> and <c>-shm</c> files beside it. The first of these that is set applies:
/// <list type="number">
///   <item><c>Database:Path</c>, the database's absolute file path;</item>
///   <item><c>toolgateway.db</c> in <c>HEYSTACK_DATA_DIR</c>, the data folder that the Heystack hub's launcher sets for
///   each app, keeps across deploys and backs up;</item>
///   <item><c>toolgateway.db</c> in the content root, as before. Under the hub that is the release folder, which the
///   next deploy replaces.</item>
/// </list>
/// The folder that holds the database is created when it is missing. An account worker keeps its database in its
/// account directory instead (<see cref="AccountMode.DatabasePath"/>) and reads neither setting.
/// </summary>
/// <remarks>
/// As with the gateway's other settings, a value that cannot mean what was intended stops the host at startup rather
/// than put the database somewhere else: a <c>Database:Path</c> that is empty (a JSON null included), relative,
/// malformed, a list or an object, or that names a folder; any other key under <c>Database</c>, or a single value for
/// the whole section; and a <c>HEYSTACK_DATA_DIR</c> that is relative or malformed or that names a file. The messages
/// name the setting but never repeat its value. <c>HEYSTACK_DATA_DIR</c> is read only when <c>Database:Path</c> is not
/// set, and an empty one counts as not set.
/// </remarks>
public sealed record DataLocation(string DatabasePath, DataLocationSource Source)
{
    /// <summary>Configuration section of the database settings.</summary>
    public const string SectionName = "Database";

    /// <summary>Key, within <see cref="SectionName"/>, of the database's file path.</summary>
    public const string PathKey = "Path";

    /// <summary>Configuration key of the database's absolute file path (environment variable <c>Database__Path</c>).</summary>
    public const string PathSetting = SectionName + ":" + PathKey;

    /// <summary>Environment variable that the Heystack hub's launcher sets to the app's data folder.</summary>
    public const string HubDataFolderVariable = "HEYSTACK_DATA_DIR";

    /// <summary>File name of the database in the hub's data folder and in the content root.</summary>
    public const string DefaultFileName = "toolgateway.db";

    private const string ExampleFile = @"D:\Data\toolgateway.db";
    private const string ExampleFolder = @"D:\Data\toolgateway";

    /// <summary>How the startup log explains the choice.</summary>
    public string Description => Source switch
    {
        DataLocationSource.Setting => $"from {PathSetting}",
        DataLocationSource.HubDataFolder => $"in {HubDataFolderVariable}, the Heystack hub's data folder for this app",
        _ => $"in the content root, as neither {PathSetting} nor {HubDataFolderVariable} is set"
    };

    /// <summary>
    /// Returns where the database is kept, from <paramref name="configuration"/> (<c>Database:Path</c>),
    /// <paramref name="environment"/> (<c>HEYSTACK_DATA_DIR</c>) and <paramref name="contentRootPath"/>, in that order,
    /// and creates the folder that holds it. Throws <see cref="InvalidOperationException"/> for a setting that cannot
    /// be used, or when that folder cannot be created.
    /// </summary>
    public static DataLocation Resolve(IConfiguration configuration, Func<string, string?> environment, string contentRootPath)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentRootPath);

        var location = Choose(configuration, environment, contentRootPath);
        if (Directory.Exists(location.DatabasePath))
        {
            throw new InvalidOperationException(location.Source == DataLocationSource.Setting
                ? $"{PathSetting} names a folder; it must name the database file."
                : $"{(location.Source == DataLocationSource.HubDataFolder ? HubDataFolderVariable : "The content root")} " +
                  $"holds a folder named {DefaultFileName} where the database file belongs.");
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(location.DatabasePath)!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // Not ex.Message, nor ex as the inner exception: both name the folder, and so repeat the configured value.
            throw new InvalidOperationException(
                $"The folder for the database ({location.Description}) could not be created: {FolderFailure(ex)}.");
        }

        return location;
    }

    // Why a folder could not be created, without the path that the exception's own message names.
    private static string FolderFailure(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "access was denied",
        PathTooLongException => "the path is too long",
        DirectoryNotFoundException or DriveNotFoundException => "a drive or folder above it does not exist",
        IOException => $"a file is in the way, the drive is not ready, or another I/O error occurred (HRESULT 0x{ex.HResult:X8})",
        _ => "the path is not supported"
    };

    private static DataLocation Choose(IConfiguration configuration, Func<string, string?> environment, string contentRootPath)
    {
        var section = configuration.GetSection(SectionName);
        var errors = new List<string>();

        // A single value for the whole section, such as one Database environment variable, would leave Path unset.
        if (!string.IsNullOrEmpty(section.Value))
            errors.Add($"{SectionName} is a single value rather than an object. Set {PathSetting} (environment variable {SectionName}__{PathKey}) instead.");

        // Path is set when it is among the section's keys, even with a null value: configuration reads a JSON null, and
        // an empty JSON object or list, as null, and those are refused as empty. A misspelled key would otherwise leave
        // the database where it was, without a word.
        string? configuredPath = null;
        foreach (var child in section.GetChildren())
        {
            if (!child.Key.Equals(PathKey, StringComparison.OrdinalIgnoreCase))
                errors.Add($"{SectionName}:{child.Key} is not a setting; the only database setting is {PathSetting}.");
            else if (child.GetChildren().Any())
                errors.Add($"{PathSetting} must be a single value, not a list or an object.");
            else if (FileProblem(child.Value ?? string.Empty) is { } problem)
                errors.Add($"{PathSetting} {problem}");
            else
                configuredPath = Path.GetFullPath(child.Value!);
        }

        if (errors.Count > 0)
            throw new InvalidOperationException(string.Join(" ", errors));
        if (configuredPath is not null)
            return new DataLocation(configuredPath, DataLocationSource.Setting);

        var hubFolder = environment(HubDataFolderVariable);
        if (!string.IsNullOrEmpty(hubFolder))
        {
            if (FolderProblem(hubFolder) is { } problem)
                throw new InvalidOperationException($"{HubDataFolderVariable} {problem}");
            return new DataLocation(Path.Combine(Path.GetFullPath(hubFolder), DefaultFileName), DataLocationSource.HubDataFolder);
        }

        return new DataLocation(Path.Combine(contentRootPath, DefaultFileName), DataLocationSource.ContentRoot);
    }

    // Why value cannot be the database's file path, or null when it can.
    private static string? FileProblem(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return $"is set but empty. Remove it to use the default location, or set it to an absolute file path such as {ExampleFile}.";
        if (PathProblem(value, "file", ExampleFile) is { } problem)
            return problem;
        // SQLite needs a file name: "D:\Data\" and "D:\Data\.." name folders.
        if (Path.EndsInDirectorySeparator(value) || Path.GetFileName(value) is "." or ".." ||
            Path.GetFileName(Path.GetFullPath(value)).Length == 0)
            return "must name the database file, not a folder.";
        return null;
    }

    // Why value cannot be the data folder, or null when it can.
    private static string? FolderProblem(string value)
    {
        if (PathProblem(value, "folder", ExampleFolder) is { } problem)
            return problem;
        if (File.Exists(Path.GetFullPath(value)))
            return "names a file; it must name the app's data folder.";
        return null;
    }

    // Why value is not an absolute path that can name a file or folder, or null when it is. Path.GetFullPath leaves
    // characters such as ':' and '*' in place, so each name in the path is checked as well, as written: resolving ".."
    // first would drop a malformed name before it is seen.
    private static string? PathProblem(string value, string kind, string example)
    {
        // Before the platform's own rules: Linux and macOS refuse only NUL, so a trailing newline would name another file.
        if (value.Any(char.IsControl))
            return $"is not a valid {kind} path: it contains a control character.";
        if (value.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            return $"is not a valid {kind} path: it contains a character that paths cannot hold.";
        if (!Path.IsPathFullyQualified(value))
            return $"must be an absolute {kind} path, such as {example}. A relative path would depend on the folder the host starts in.";

        // "." and ".." hold no such character, so they pass and are resolved below.
        var names = value[Path.GetPathRoot(value.AsSpan()).Length..]
            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        if (names.Any(name => name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            return $"is not a valid {kind} path: a folder or file name in it contains a character that names cannot hold, such as ':', '*' or '?'.";

        try
        {
            Path.GetFullPath(value);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return $"is not a valid {kind} path.";
        }

        return null;
    }
}
