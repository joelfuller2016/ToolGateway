using System.Diagnostics;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.AiCounsel.Tests;

/// <summary>
/// Unit test that verifies the Python server module can be imported successfully,
/// confirming all dependencies are installed in the venv.
/// </summary>
public sealed class PythonImportTest : IPluginTest<AiCounselPlugin>
{
    private readonly AiCounselConfig _config;

    public PythonImportTest(IOptions<AiCounselConfig> config) => _config = config.Value;

    public string TestName => "python-import";
    public string Description => "Verifies the Python server module imports without errors";
    public TestCategory Category => TestCategory.Smoke;
    public string PluginName => "ai-counsel";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var pythonPath = _config.PythonPath;
            var localPath = _config.LocalPath;

            if (!File.Exists(pythonPath) || !Directory.Exists(localPath))
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "Python or project path not found", sw.Elapsed, null);
            }

            var psi = new ProcessStartInfo
            {
                FileName = pythonPath,
                WorkingDirectory = localPath,
                ArgumentList = { "-c", "import server; print('OK')" },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.Environment["PYTHONPATH"] = localPath;
            psi.Environment.Remove("CLAUDECODE");

            using var process = Process.Start(psi);
            if (process is null)
            {
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "Failed to start Python process", sw.Elapsed, null);
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(30));

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cts.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(cts.Token);

            try
            {
                await Task.WhenAll(stdoutTask, stderrTask);
                await process.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                sw.Stop();
                return new TestResult(false, TestName, PluginName, Category,
                    "Python import timed out after 30s", sw.Elapsed, null);
            }

            var stdout = stdoutTask.Result;
            var stderr = stderrTask.Result;
            sw.Stop();

            var passed = process.ExitCode == 0 && stdout.Trim().Contains("OK");

            return new TestResult(passed, TestName, PluginName, Category,
                passed
                    ? "Python server module imports successfully"
                    : $"Import failed (exit {process.ExitCode}): {stderr[..Math.Min(200, stderr.Length)]}",
                sw.Elapsed,
                passed ? null : stderr);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TestResult(false, TestName, PluginName, Category,
                $"Python import test failed: {ex.Message}", sw.Elapsed, ex.Message) { Exception = ex };
        }
    }
}
