using System.Diagnostics;
using CliWrap;
using CliWrap.Buffered;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;

namespace ToolGateway.Plugins.OpenCli;

/// <summary>
/// Background service that manages the OpenCLI daemon lifecycle.
/// Starts the daemon on initialization, performs periodic health polling, and restarts on failure.
/// </summary>
public sealed class DaemonManager : BackgroundService
{
    private readonly ILogger<DaemonManager> _logger;
    private readonly OpenCliConfig _config;
    private readonly HttpClient _httpClient;

    private Process? _daemonProcess;
    private readonly object _processLock = new();
    private int _consecutiveSpawnFailures;

    /// <summary>
    /// The installed version of the opencli CLI, or null if not installed.
    /// </summary>
    public string? InstalledVersion { get; private set; }

    /// <summary>
    /// Whether the opencli CLI is installed and available.
    /// </summary>
    public bool IsInstalled => InstalledVersion is not null;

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

    public DaemonManager(ILogger<DaemonManager> logger, IOptions<OpenCliConfig> config)
    {
        _logger = logger;
        _config = config.Value;
        _httpClient = new HttpClient
        {
            BaseAddress = new Uri($"http://localhost:{_config.DaemonPort}"),
            Timeout = TimeSpan.FromSeconds(5)
        };
        _httpClient.DefaultRequestHeaders.Add("X-OpenCLI", "1");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!PluginAutoStart.ShouldStart(_config.Enabled, _config.DaemonAutoStart))
        {
            _logger.LogInformation("Daemon auto-start is disabled (plugin disabled or DaemonAutoStart off), skipping");
            return;
        }

        // Ensure opencli is installed before attempting daemon start
        if (!await EnsureOpenCliInstalledAsync(stoppingToken))
        {
            _logger.LogError("OpenCLI is not installed and auto-install failed. Daemon cannot start.");
            return;
        }

        // Initial startup
        if (!await IsDaemonReachableAsync(stoppingToken))
        {
            await SpawnDaemonAsync(stoppingToken);
        }
        else
        {
            _logger.LogInformation("OpenCLI daemon already running on port {Port}", _config.DaemonPort);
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
                    _logger.LogWarning("Daemon health check failed (attempt {Attempt}/3), attempting restart",
                        _consecutiveSpawnFailures);
                    await SpawnDaemonAsync(stoppingToken);
                }
                else if (_consecutiveSpawnFailures == 4)
                {
                    _logger.LogWarning("Daemon repeatedly unreachable. Silencing restart attempts. Use /setup page to diagnose.");
                }
                // After 4 failures, stay silent but keep polling in case daemon comes up externally
            }
            else
            {
                if (_consecutiveSpawnFailures > 0)
                    _logger.LogInformation("Daemon reconnected after {Failures} failure(s)", _consecutiveSpawnFailures);
                _consecutiveSpawnFailures = 0;
            }
        }
    }

    /// <summary>
    /// Restarts the daemon by killing the current process and spawning a new one.
    /// </summary>
    public async Task RestartAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("Restarting OpenCLI daemon");
        KillDaemon();
        await Task.Delay(1000, ct);
        await SpawnDaemonAsync(ct);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await KillDaemonAsync(cancellationToken);
        await base.StopAsync(cancellationToken);
    }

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
                _logger.LogInformation("Killed daemon process {PID}, waiting for exit", process.Id);
                // Wait up to 5 seconds for the process to actually exit
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                try { await process.WaitForExitAsync(cts.Token); }
                catch (OperationCanceledException) { /* timeout is acceptable */ }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error killing daemon process");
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

    private async Task<bool> IsDaemonReachableAsync(CancellationToken ct)
    {
        try
        {
            var response = await _httpClient.GetAsync("/status", ct);
            // 403 means daemon is running but has CSRF protection enabled (v1.3.1+).
            // The extension handles auth automatically — treat 403 as reachable.
            return response.IsSuccessStatusCode
                || response.StatusCode == System.Net.HttpStatusCode.Forbidden;
        }
        catch
        {
            return false;
        }
    }

    private async Task SpawnDaemonAsync(CancellationToken ct)
    {
        KillDaemon();

        var nodePath = _config.NodePath ?? "node";
        var repoPath = _config.LocalPath;

        if (string.IsNullOrWhiteSpace(repoPath))
        {
            _logger.LogError("Cannot start daemon: LocalPath is not configured");
            return;
        }

        // Look for the daemon entry point in the repository
        var daemonPath = Path.Combine(repoPath, "src", "daemon.ts");
        var daemonJsPath = Path.Combine(repoPath, "dist", "daemon.js");
        var entryPoint = File.Exists(daemonJsPath) ? daemonJsPath : daemonPath;

        if (!File.Exists(entryPoint))
        {
            // Fall back to using the globally installed opencli daemon command
            _logger.LogInformation("Daemon entry point not found at {Path}, trying opencli daemon start", entryPoint);
            try
            {
                var result = await Cli.Wrap("cmd.exe")
                    .WithArguments(["/c", $"opencli daemon start --port {_config.DaemonPort}"])
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteBufferedAsync(ct);

                if (result.ExitCode == 0)
                {
                    _logger.LogInformation("Daemon started via opencli CLI");
                }
                else
                {
                    _logger.LogError("Failed to start daemon via CLI: {Error}", result.StandardError);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to start daemon via opencli CLI");
            }
            return;
        }

        try
        {
            var processInfo = new ProcessStartInfo
            {
                FileName = nodePath,
                Arguments = $"\"{entryPoint}\" --port {_config.DaemonPort}",
                WorkingDirectory = repoPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            var process = Process.Start(processInfo);
            if (process is null)
            {
                _logger.LogError("Failed to start daemon process");
                return;
            }

            lock (_processLock)
            {
                _daemonProcess = process;
            }

            _logger.LogInformation("OpenCLI daemon started with PID {PID} on port {Port}", process.Id, _config.DaemonPort);

            // Give it a moment to initialize
            await Task.Delay(2000, ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to spawn OpenCLI daemon");
        }
    }

    /// <summary>
    /// Checks whether opencli is installed and installs it via npm if not found.
    /// Also clones the repo to LocalPath if configured and not already present.
    /// </summary>
    private async Task<bool> EnsureOpenCliInstalledAsync(CancellationToken ct)
    {
        InstallError = null;

        // Step 1: Check if opencli is already available
        try
        {
            var result = await Cli.Wrap("cmd.exe")
                .WithArguments(["/c", "opencli --version"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            if (result.ExitCode == 0)
            {
                InstalledVersion = result.StandardOutput.Trim();
                _logger.LogInformation("OpenCLI is installed: {Version}", InstalledVersion);
            }
            else
            {
                // Not found — attempt installation
                _logger.LogInformation("OpenCLI not found on PATH, installing via npm...");
                if (!await InstallOpenCliAsync(ct))
                    return false;
            }
        }
        catch
        {
            _logger.LogInformation("OpenCLI not found on PATH, installing via npm...");
            if (!await InstallOpenCliAsync(ct))
                return false;
        }

        // Step 2: Clone repo if LocalPath is configured and doesn't exist
        if (!string.IsNullOrWhiteSpace(_config.LocalPath) && !Directory.Exists(_config.LocalPath))
        {
            var repoUrl = _config.RepositoryUrl ?? "https://github.com/jackwener/opencli.git";
            _logger.LogInformation("Cloning OpenCLI repo to {Path}", _config.LocalPath);
            try
            {
                var cloneResult = await Cli.Wrap("git")
                    .WithArguments(["clone", repoUrl, _config.LocalPath])
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteBufferedAsync(ct);

                if (cloneResult.ExitCode == 0)
                {
                    _logger.LogInformation("Cloned OpenCLI repo successfully");

                    // npm install in the cloned repo
                    var npmResult = await Cli.Wrap("cmd.exe")
                        .WithArguments(["/c", "npm install --production"])
                        .WithWorkingDirectory(_config.LocalPath)
                        .WithValidation(CommandResultValidation.None)
                        .ExecuteBufferedAsync(ct);

                    if (npmResult.ExitCode != 0)
                        _logger.LogWarning("npm install in cloned repo returned exit code {ExitCode}: {Error}",
                            npmResult.ExitCode, npmResult.StandardError);
                }
                else
                {
                    _logger.LogWarning("Failed to clone OpenCLI repo (exit {ExitCode}): {Error}",
                        cloneResult.ExitCode, cloneResult.StandardError);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to clone OpenCLI repo to {Path}", _config.LocalPath);
            }
        }

        return true;
    }

    /// <summary>
    /// Installs opencli globally via npm and verifies the installation.
    /// </summary>
    private async Task<bool> InstallOpenCliAsync(CancellationToken ct)
    {
        try
        {
            var installResult = await Cli.Wrap("cmd.exe")
                .WithArguments(["/c", "npm install -g @jackwener/opencli"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            if (installResult.ExitCode != 0)
            {
                InstallError = $"npm install failed (exit {installResult.ExitCode}): {installResult.StandardError}";
                _logger.LogError("Failed to install OpenCLI: {Error}", installResult.StandardError);
                return false;
            }

            _logger.LogInformation("OpenCLI installed via npm, verifying...");
        }
        catch (Exception ex)
        {
            InstallError = $"npm install threw: {ex.Message}";
            _logger.LogError(ex, "Failed to run npm install for OpenCLI");
            return false;
        }

        // Verify installation
        try
        {
            var verifyResult = await Cli.Wrap("cmd.exe")
                .WithArguments(["/c", "opencli --version"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            if (verifyResult.ExitCode == 0)
            {
                InstalledVersion = verifyResult.StandardOutput.Trim();
                _logger.LogInformation("OpenCLI installed successfully: {Version}", InstalledVersion);
                return true;
            }

            InstallError = "Installation succeeded but opencli --version still fails";
            _logger.LogError("OpenCLI installed but not verifiable: {Error}", verifyResult.StandardError);
            return false;
        }
        catch (Exception ex)
        {
            InstallError = $"Post-install verification failed: {ex.Message}";
            _logger.LogError(ex, "OpenCLI post-install verification failed");
            return false;
        }
    }

    /// <summary>
    /// Reinstalls opencli by running npm install -g and returns whether installation succeeded.
    /// Can be triggered from the UI via the /api/opencli/install endpoint.
    /// </summary>
    public async Task<bool> ReinstallAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("Reinstalling OpenCLI...");
        InstalledVersion = null;
        InstallError = null;

        if (!await InstallOpenCliAsync(ct))
            return false;

        // Also re-clone repo if LocalPath is configured and doesn't exist
        if (!string.IsNullOrWhiteSpace(_config.LocalPath) && !Directory.Exists(_config.LocalPath))
        {
            var repoUrl = _config.RepositoryUrl ?? "https://github.com/jackwener/opencli.git";
            _logger.LogInformation("Cloning OpenCLI repo to {Path}", _config.LocalPath);
            try
            {
                var cloneResult = await Cli.Wrap("git")
                    .WithArguments(["clone", repoUrl, _config.LocalPath])
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteBufferedAsync(ct);

                if (cloneResult.ExitCode == 0)
                {
                    await Cli.Wrap("cmd.exe")
                        .WithArguments(["/c", "npm install --production"])
                        .WithWorkingDirectory(_config.LocalPath)
                        .WithValidation(CommandResultValidation.None)
                        .ExecuteBufferedAsync(ct);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to clone OpenCLI repo during reinstall");
            }
        }

        return true;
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
                    _logger.LogInformation("Killed daemon process {PID}", _daemonProcess.Id);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error killing daemon process");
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
