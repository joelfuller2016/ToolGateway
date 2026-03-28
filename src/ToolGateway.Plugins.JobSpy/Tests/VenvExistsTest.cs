using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.JobSpy.Tests;

/// <summary>
/// Checks whether the Python virtual environment directory exists.
/// </summary>
public sealed class VenvExistsTest : IPluginTest<JobSpyPlugin>
{
    private readonly JobSpyConfig _config;

    public VenvExistsTest(IOptions<JobSpyConfig> config)
    {
        _config = config.Value;
    }

    public string TestName => "venv-exists";
    public string Description => "Checks that the .venv directory exists inside the repository path";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "jobspy";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        if (!_config.UseVenv)
        {
            sw.Stop();
            return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
                "UseVenv is disabled, skipping venv check", sw.Elapsed, null));
        }

        var path = _config.LocalPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            sw.Stop();
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                "LocalPath is not configured", sw.Elapsed, null));
        }

        var venvPath = Path.Combine(path, ".venv");
        var exists = Directory.Exists(venvPath);

        // Also check for the python executable inside the venv
        var pythonExe = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(
                System.Runtime.InteropServices.OSPlatform.Windows)
            ? Path.Combine(venvPath, "Scripts", "python.exe")
            : Path.Combine(venvPath, "bin", "python");

        var hasPython = File.Exists(pythonExe);
        sw.Stop();

        if (exists && hasPython)
        {
            return Task.FromResult(new TestResult(true, TestName, PluginName, Category,
                $"Virtual environment exists at {venvPath} with Python executable", sw.Elapsed, null));
        }

        if (exists)
        {
            return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
                $".venv directory exists at {venvPath} but Python executable not found at {pythonExe}",
                sw.Elapsed, null));
        }

        return Task.FromResult(new TestResult(false, TestName, PluginName, Category,
            $".venv directory not found at {venvPath}. Run POST /api/jobspy/install to create it.",
            sw.Elapsed, null));
    }
}
