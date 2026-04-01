using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobSync.Tests;

/// <summary>
/// Reads package.json from the local repository and verifies it contains the required top-level fields.
/// </summary>
public sealed class PackageJsonValidTest : IPluginTest<JobSyncPlugin>
{
    private readonly JobSyncConfig _config;

    public PackageJsonValidTest(IOptions<JobSyncConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "package-json-valid";
    public string Description => "Reads package.json and verifies it has 'name', 'scripts', and 'dependencies'";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "jobsync";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var localPath = _config.LocalPath ?? "";

        var pkgPath = Path.Combine(localPath, "package.json");
        if (!File.Exists(pkgPath))
        {
            sw.Stop();
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                $"package.json not found at {pkgPath}", sw.Elapsed, null));
        }

        JsonDocument doc;
        try
        {
            var json = File.ReadAllText(pkgPath);
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            sw.Stop();
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                "package.json is not valid JSON", sw.Elapsed, ex.Message));
        }

        using (doc)
        {
            var missing = new List<string>();
            var root = doc.RootElement;

            if (!root.TryGetProperty("name", out _))
                missing.Add("'name'");

            if (!root.TryGetProperty("scripts", out _))
                missing.Add("'scripts'");

            if (!root.TryGetProperty("dependencies", out _))
                missing.Add("'dependencies'");

            sw.Stop();

            if (missing.Count == 0)
            {
                return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
                    "package.json is valid and contains 'name', 'scripts', and 'dependencies'",
                    sw.Elapsed, null));
            }

            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                $"package.json is missing required fields: {string.Join(", ", missing)}", sw.Elapsed, null));
        }
    }
}
