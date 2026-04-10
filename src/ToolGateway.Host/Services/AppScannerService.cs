using CliWrap;
using CliWrap.Buffered;

namespace ToolGateway.Host.Services;

/// <summary>
/// Scans a folder for potential applications by detecting git repos and project files.
/// </summary>
public sealed class AppScannerService
{
    private readonly ILogger<AppScannerService> _logger;

    public AppScannerService(ILogger<AppScannerService> logger) => _logger = logger;

    /// <summary>
    /// Scans immediate subdirectories of the given folder for applications.
    /// </summary>
    public async Task<List<ScannedApp>> ScanFolderAsync(string folderPath, CancellationToken ct)
    {
        var results = new List<ScannedApp>();

        if (!Directory.Exists(folderPath))
            return results;

        foreach (var dir in Directory.GetDirectories(folderPath))
        {
            ct.ThrowIfCancellationRequested();

            var gitDir = Path.Combine(dir, ".git");
            if (!Directory.Exists(gitDir))
                continue;

            var name = Path.GetFileName(dir);
            var appType = DetectAppType(dir);
            var launchCommand = InferLaunchCommand(dir, appType);
            var remoteUrl = await GetGitRemoteAsync(dir, ct);
            var branch = await GetGitBranchAsync(dir, ct);

            results.Add(new ScannedApp
            {
                Name = name,
                LocalPath = dir,
                GitRemoteUrl = remoteUrl,
                GitBranch = branch,
                AppType = appType,
                LaunchCommand = launchCommand
            });
        }

        _logger.LogInformation("Scanned {Folder}: found {Count} app(s)", folderPath, results.Count);
        return results;
    }

    private static string DetectAppType(string dir)
    {
        if (Directory.GetFiles(dir, "*.sln").Length > 0 ||
            Directory.GetFiles(dir, "*.slnx").Length > 0 ||
            Directory.GetFiles(dir, "*.csproj").Length > 0)
            return "dotnet";

        if (File.Exists(Path.Combine(dir, "package.json")))
            return "node";

        if (File.Exists(Path.Combine(dir, "requirements.txt")) ||
            File.Exists(Path.Combine(dir, "setup.py")) ||
            File.Exists(Path.Combine(dir, "pyproject.toml")))
            return "python";

        if (File.Exists(Path.Combine(dir, "docker-compose.yml")) ||
            File.Exists(Path.Combine(dir, "docker-compose.yaml")) ||
            File.Exists(Path.Combine(dir, "Dockerfile")))
            return "docker";

        if (File.Exists(Path.Combine(dir, "Cargo.toml")))
            return "rust";

        if (File.Exists(Path.Combine(dir, "go.mod")))
            return "go";

        return "unknown";
    }

    private static string? InferLaunchCommand(string dir, string appType)
    {
        return appType switch
        {
            "dotnet" => "dotnet run",
            "node" => "npm start",
            "python" => "python main.py",
            "docker" => "docker compose up -d",
            "rust" => "cargo run",
            "go" => "go run .",
            _ => null
        };
    }

    private static async Task<string?> GetGitRemoteAsync(string dir, CancellationToken ct)
    {
        try
        {
            var result = await Cli.Wrap("git")
                .WithArguments(["-C", dir, "remote", "get-url", "origin"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            return result.ExitCode == 0 ? result.StandardOutput.Trim() : null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string?> GetGitBranchAsync(string dir, CancellationToken ct)
    {
        try
        {
            var result = await Cli.Wrap("git")
                .WithArguments(["-C", dir, "rev-parse", "--abbrev-ref", "HEAD"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            return result.ExitCode == 0 ? result.StandardOutput.Trim() : null;
        }
        catch
        {
            return null;
        }
    }
}

public sealed record ScanRequest(string FolderPath);

public sealed class ScannedApp
{
    public string Name { get; set; } = string.Empty;
    public string LocalPath { get; set; } = string.Empty;
    public string? GitRemoteUrl { get; set; }
    public string? GitBranch { get; set; }
    public string? AppType { get; set; }
    public string? LaunchCommand { get; set; }
}
