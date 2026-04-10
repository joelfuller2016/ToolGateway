using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Tests AppScannerService by creating temporary directories with marker files
/// and verifying that app type detection and launch command inference work correctly.
/// Uses real filesystem operations, no mocks.
/// </summary>
public sealed class AppScannerDetectionTest : IPluginTest<ProxyGatewayMarker>
{
    public string TestName => "app-scanner-detection";
    public string Description => "Tests folder scanning, app type detection, and launch command inference";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "local-apps";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var logger = LoggerFactory.Create(_ => { }).CreateLogger<AppScannerService>();
        var scanner = new AppScannerService(logger);

        var rootDir = Path.Combine(Path.GetTempPath(), $"tg-scan-test-{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(rootDir);

            // Create test directories with marker files + .git folders
            CreateTestApp(rootDir, "my-dotnet-app", ".git", "App.csproj");
            CreateTestApp(rootDir, "my-node-app", ".git", "package.json");
            CreateTestApp(rootDir, "my-python-app", ".git", "requirements.txt");
            CreateTestApp(rootDir, "my-docker-app", ".git", "Dockerfile");
            CreateTestApp(rootDir, "my-rust-app", ".git", "Cargo.toml");
            CreateTestApp(rootDir, "my-go-app", ".git", "go.mod");
            CreateTestApp(rootDir, "not-a-git-repo", null, "package.json"); // No .git → should be skipped

            var results = await scanner.ScanFolderAsync(rootDir, ct);

            // Should find 6 apps (not 7 — the non-git one is skipped)
            if (results.Count != 6)
                errors.Add($"Expected 6 scanned apps, got {results.Count}");

            // Verify type detection
            AssertAppType(results, "my-dotnet-app", "dotnet", errors);
            AssertAppType(results, "my-node-app", "node", errors);
            AssertAppType(results, "my-python-app", "python", errors);
            AssertAppType(results, "my-docker-app", "docker", errors);
            AssertAppType(results, "my-rust-app", "rust", errors);
            AssertAppType(results, "my-go-app", "go", errors);

            // Verify launch commands
            AssertLaunchCmd(results, "my-dotnet-app", "dotnet run", errors);
            AssertLaunchCmd(results, "my-node-app", "npm start", errors);
            AssertLaunchCmd(results, "my-docker-app", "docker compose up -d", errors);

            // Verify non-git folder was skipped
            if (results.Any(r => r.Name == "not-a-git-repo"))
                errors.Add("Non-git directory should have been skipped");

            // Verify paths are set
            foreach (var r in results)
            {
                if (string.IsNullOrWhiteSpace(r.LocalPath))
                    errors.Add($"App '{r.Name}' has empty LocalPath");
            }

            // Test scanning a non-existent folder returns empty
            var emptyResults = await scanner.ScanFolderAsync(@"C:\__does_not_exist_xyz__", ct);
            if (emptyResults.Count != 0)
                errors.Add($"Scanning non-existent folder returned {emptyResults.Count} results");
        }
        catch (Exception ex)
        {
            errors.Add($"Exception: {ex.Message}");
        }
        finally
        {
            // Cleanup temp directories
            try { Directory.Delete(rootDir, recursive: true); }
            catch { /* best effort */ }
        }

        sw.Stop();

        if (errors.Count > 0)
        {
            return new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} scanner error(s)", sw.Elapsed,
                string.Join("\n", errors));
        }

        return new TestResult(true, TestName, PluginName, Category,
            "App type detection and scanning working correctly for all 6 app types",
            sw.Elapsed, null);
    }

    private static void CreateTestApp(string root, string name, string? gitDir, string markerFile)
    {
        var appDir = Path.Combine(root, name);
        Directory.CreateDirectory(appDir);

        if (gitDir is not null)
            Directory.CreateDirectory(Path.Combine(appDir, gitDir));

        File.WriteAllText(Path.Combine(appDir, markerFile), "");
    }

    private static void AssertAppType(List<ScannedApp> results, string name, string expectedType, List<string> errors)
    {
        var app = results.FirstOrDefault(r => r.Name == name);
        if (app is null)
            errors.Add($"App '{name}' not found in scan results");
        else if (app.AppType != expectedType)
            errors.Add($"App '{name}': expected type '{expectedType}', got '{app.AppType}'");
    }

    private static void AssertLaunchCmd(List<ScannedApp> results, string name, string expectedCmd, List<string> errors)
    {
        var app = results.FirstOrDefault(r => r.Name == name);
        if (app?.LaunchCommand != expectedCmd)
            errors.Add($"App '{name}': expected launch cmd '{expectedCmd}', got '{app?.LaunchCommand}'");
    }
}
