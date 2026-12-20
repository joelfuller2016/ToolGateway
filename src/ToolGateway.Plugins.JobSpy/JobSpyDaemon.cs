using System.Diagnostics;
using System.Runtime.InteropServices;
using CliWrap;
using CliWrap.Buffered;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;

namespace ToolGateway.Plugins.JobSpy;

/// <summary>
/// Background service that manages the JobSpy Python daemon lifecycle.
/// Handles Python/venv detection, daemon startup, periodic health polling, and automatic restarts.
/// </summary>
public sealed class JobSpyDaemon : BackgroundService
{
    private readonly ILogger<JobSpyDaemon> _logger;
    private readonly JobSpyConfig _config;
    private readonly HttpClient _httpClient;

    private Process? _daemonProcess;
    private readonly object _processLock = new();
    private int _consecutiveSpawnFailures;

    /// <summary>
    /// Detected Python interpreter version string, or null if not yet detected.
    /// </summary>
    public string? PythonVersion { get; private set; }

    /// <summary>
    /// Whether the Python environment is installed and the JobSpy package is available.
    /// </summary>
    public bool IsInstalled { get; private set; }

    /// <summary>
    /// Error message from the most recent install attempt, or null if no error.
    /// </summary>
    public string? InstallError { get; private set; }

    /// <summary>
    /// Whether the daemon process is currently running.
    /// </summary>
    public bool IsRunning
    {
        get
        {
            lock (_processLock)
            {
                return _daemonProcess is { HasExited: false };
            }
        }
    }

    /// <summary>
    /// OS process identifier of the daemon, or null if not running.
    /// </summary>
    public int? ProcessId
    {
        get
        {
            lock (_processLock)
            {
                return _daemonProcess is { HasExited: false } p ? p.Id : null;
            }
        }
    }

    public JobSpyDaemon(ILogger<JobSpyDaemon> logger, IOptions<JobSpyConfig> config)
    {
        _logger = logger;
        _config = config.Value;
        _httpClient = new HttpClient
        {
            BaseAddress = new Uri($"http://localhost:{_config.DaemonPort}"),
            Timeout = TimeSpan.FromSeconds(5)
        };
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!PluginAutoStart.ShouldStart(_config.Enabled, _config.DaemonAutoStart))
        {
            _logger.LogInformation("JobSpy daemon auto-start is disabled (plugin disabled or DaemonAutoStart off), skipping");
            return;
        }

        // Ensure Python environment is ready before attempting daemon start
        if (!await EnsurePythonEnvironmentAsync(stoppingToken))
        {
            _logger.LogError("Python environment setup failed. JobSpy daemon cannot start.");
            return;
        }

        // Initial startup
        if (!await IsDaemonReachableAsync(stoppingToken))
        {
            await SpawnDaemonAsync(stoppingToken);
        }
        else
        {
            _logger.LogInformation("JobSpy daemon already running on port {Port}", _config.DaemonPort);
        }

        // Health polling loop
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await timer.WaitForNextTickAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (!await IsDaemonReachableAsync(stoppingToken))
            {
                _consecutiveSpawnFailures++;
                if (_consecutiveSpawnFailures <= 3)
                {
                    _logger.LogWarning("JobSpy daemon health check failed (attempt {Attempt}/3), attempting restart",
                        _consecutiveSpawnFailures);
                    await SpawnDaemonAsync(stoppingToken);
                }
                else if (_consecutiveSpawnFailures == 4)
                {
                    _logger.LogWarning("JobSpy daemon repeatedly unreachable. Silencing restart attempts. Use /api/jobspy/status to diagnose.");
                }
            }
            else
            {
                if (_consecutiveSpawnFailures > 0)
                    _logger.LogInformation("JobSpy daemon reconnected after {Failures} failure(s)", _consecutiveSpawnFailures);
                _consecutiveSpawnFailures = 0;
            }
        }
    }

    /// <summary>
    /// Restarts the daemon by killing the current process and spawning a new one.
    /// </summary>
    public async Task RestartAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("Restarting JobSpy daemon");
        KillDaemon();
        await Task.Delay(1000, ct);
        await SpawnDaemonAsync(ct);
    }

    /// <summary>
    /// Reinstalls the Python environment and JobSpy package from scratch.
    /// </summary>
    public async Task<bool> ReinstallAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("Reinstalling JobSpy Python environment...");
        IsInstalled = false;
        InstallError = null;
        PythonVersion = null;

        if (!await EnsurePythonEnvironmentAsync(ct))
            return false;

        return true;
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await KillDaemonAsync(cancellationToken);
        await base.StopAsync(cancellationToken);
    }

    // ── Python environment setup ──────────────────────────────

    /// <summary>
    /// Detects Python, creates a venv if configured, clones the repo, and installs dependencies.
    /// </summary>
    private async Task<bool> EnsurePythonEnvironmentAsync(CancellationToken ct)
    {
        InstallError = null;

        // Step 1: Detect Python
        var pythonExe = _config.PythonPath ?? "python";
        try
        {
            var result = await Cli.Wrap(pythonExe)
                .WithArguments(["--version"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            if (result.ExitCode == 0)
            {
                PythonVersion = result.StandardOutput.Trim();
                _logger.LogInformation("Python detected: {Version}", PythonVersion);
            }
            else
            {
                InstallError = "Python not found. Install Python 3.10+ from https://www.python.org/";
                _logger.LogError("{Error}", InstallError);
                return false;
            }
        }
        catch (Exception ex)
        {
            InstallError = $"Failed to detect Python: {ex.Message}";
            _logger.LogError(ex, "Failed to detect Python");
            return false;
        }

        var repoPath = _config.LocalPath;
        if (string.IsNullOrWhiteSpace(repoPath))
        {
            InstallError = "LocalPath is not configured";
            return false;
        }

        // Step 2: Clone repo if not present
        if (!Directory.Exists(repoPath))
        {
            var repoUrl = _config.RepositoryUrl ?? "https://github.com/speedyapply/JobSpy.git";
            _logger.LogInformation("Cloning JobSpy repo to {Path}", repoPath);
            try
            {
                var cloneResult = await Cli.Wrap("git")
                    .WithArguments(["clone", repoUrl, repoPath])
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteBufferedAsync(ct);

                if (cloneResult.ExitCode != 0)
                {
                    InstallError = $"git clone failed (exit {cloneResult.ExitCode}): {cloneResult.StandardError}";
                    _logger.LogError("{Error}", InstallError);
                    return false;
                }

                _logger.LogInformation("Cloned JobSpy repo successfully");
            }
            catch (Exception ex)
            {
                InstallError = $"git clone threw: {ex.Message}";
                _logger.LogError(ex, "Failed to clone JobSpy repo");
                return false;
            }
        }

        // Step 3: Create venv if configured
        if (_config.UseVenv)
        {
            var venvPath = Path.Combine(repoPath, ".venv");
            if (!Directory.Exists(venvPath))
            {
                _logger.LogInformation("Creating Python virtual environment at {Path}", venvPath);
                try
                {
                    var venvResult = await Cli.Wrap(pythonExe)
                        .WithArguments(["-m", "venv", venvPath])
                        .WithWorkingDirectory(repoPath)
                        .WithValidation(CommandResultValidation.None)
                        .ExecuteBufferedAsync(ct);

                    if (venvResult.ExitCode != 0)
                    {
                        InstallError = $"venv creation failed (exit {venvResult.ExitCode}): {venvResult.StandardError}";
                        _logger.LogError("{Error}", InstallError);
                        return false;
                    }
                }
                catch (Exception ex)
                {
                    InstallError = $"venv creation threw: {ex.Message}";
                    _logger.LogError(ex, "Failed to create venv");
                    return false;
                }
            }

            // Step 4: pip install in venv
            var venvPython = GetVenvPython(repoPath);
            _logger.LogInformation("Installing JobSpy dependencies in venv using {Python}", venvPython);
            try
            {
                // Install the package and uvicorn + fastapi
                var pipResult = await Cli.Wrap(venvPython)
                    .WithArguments(["-m", "pip", "install", "-e", ".", "uvicorn", "fastapi"])
                    .WithWorkingDirectory(repoPath)
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteBufferedAsync(ct);

                if (pipResult.ExitCode != 0)
                {
                    InstallError = $"pip install failed (exit {pipResult.ExitCode}): {pipResult.StandardError}";
                    _logger.LogError("{Error}", InstallError);
                    return false;
                }

                _logger.LogInformation("JobSpy dependencies installed successfully");
            }
            catch (Exception ex)
            {
                InstallError = $"pip install threw: {ex.Message}";
                _logger.LogError(ex, "Failed to install JobSpy dependencies");
                return false;
            }
        }
        else
        {
            // Step 4 (no venv): pip install globally
            _logger.LogInformation("Installing JobSpy dependencies globally");
            try
            {
                var pipResult = await Cli.Wrap(pythonExe)
                    .WithArguments(["-m", "pip", "install", "-e", repoPath, "uvicorn", "fastapi"])
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteBufferedAsync(ct);

                if (pipResult.ExitCode != 0)
                {
                    _logger.LogWarning("pip install returned exit code {ExitCode}: {Error}",
                        pipResult.ExitCode, pipResult.StandardError);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "pip install failed (non-venv mode)");
            }
        }

        IsInstalled = true;
        return true;
    }

    // ── Daemon lifecycle ──────────────────────────────────────

    private async Task<bool> IsDaemonReachableAsync(CancellationToken ct)
    {
        try
        {
            var response = await _httpClient.GetAsync("/health", ct);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private async Task SpawnDaemonAsync(CancellationToken ct)
    {
        KillDaemon();

        var repoPath = _config.LocalPath;
        if (string.IsNullOrWhiteSpace(repoPath))
        {
            _logger.LogError("Cannot start JobSpy daemon: LocalPath is not configured");
            return;
        }

        // Locate the server script - prefer the one bundled with the .NET output, fall back to Scripts dir
        var scriptPath = Path.Combine(AppContext.BaseDirectory, "Scripts", "jobspy_server.py");
        if (!File.Exists(scriptPath))
        {
            scriptPath = Path.Combine(
                Path.GetDirectoryName(typeof(JobSpyDaemon).Assembly.Location) ?? AppContext.BaseDirectory,
                "Scripts", "jobspy_server.py");
        }

        if (!File.Exists(scriptPath))
        {
            _logger.LogError("JobSpy server script not found at {Path}", scriptPath);
            return;
        }

        var pythonExe = _config.UseVenv
            ? GetVenvPython(repoPath)
            : _config.PythonPath ?? "python";

        try
        {
            var args = $"\"{scriptPath}\" --port {_config.DaemonPort}";
            if (!string.IsNullOrWhiteSpace(_config.ProxyUrl))
                args += $" --proxy \"{_config.ProxyUrl}\"";

            var processInfo = new ProcessStartInfo
            {
                FileName = pythonExe,
                Arguments = args,
                WorkingDirectory = repoPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            var process = Process.Start(processInfo);
            if (process is null)
            {
                _logger.LogError("Failed to start JobSpy daemon process");
                return;
            }

            lock (_processLock)
            {
                _daemonProcess = process;
            }

            _logger.LogInformation("JobSpy daemon started with PID {PID} on port {Port}", process.Id, _config.DaemonPort);

            // Give it a moment to initialize
            await Task.Delay(3000, ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to spawn JobSpy daemon");
        }
    }

    /// <summary>
    /// Returns the path to the Python executable inside the venv, respecting the current OS.
    /// </summary>
    private static string GetVenvPython(string repoPath)
    {
        var venvPath = Path.Combine(repoPath, ".venv");
        return RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? Path.Combine(venvPath, "Scripts", "python.exe")
            : Path.Combine(venvPath, "bin", "python");
    }

    // ── Process management ────────────────────────────────────

    /// <summary>
    /// Kills the daemon and waits for the process to fully exit before disposing.
    /// </summary>
    private async Task KillDaemonAsync(CancellationToken ct)
    {
        Process? process;
        lock (_processLock) { process = _daemonProcess; }

        if (process is null) return;

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                _logger.LogInformation("Killed JobSpy daemon process {PID}, waiting for exit", process.Id);
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                try { await process.WaitForExitAsync(cts.Token); }
                catch (OperationCanceledException) { /* timeout is acceptable */ }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error killing JobSpy daemon process");
        }
        finally
        {
            lock (_processLock)
            {
                process.Dispose();
                _daemonProcess = null;
            }
        }
    }

    private void KillDaemon()
    {
        lock (_processLock)
        {
            if (_daemonProcess is null) return;

            try
            {
                if (!_daemonProcess.HasExited)
                {
                    _daemonProcess.Kill(entireProcessTree: true);
                    _logger.LogInformation("Killed JobSpy daemon process {PID}", _daemonProcess.Id);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error killing JobSpy daemon process");
            }
            finally
            {
                _daemonProcess.Dispose();
                _daemonProcess = null;
            }
        }
    }

    public override void Dispose()
    {
        KillDaemon();
        _httpClient.Dispose();
        base.Dispose();
    }
}
