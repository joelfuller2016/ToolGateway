using System.Diagnostics;
using System.Text.Json;
using CliWrap;
using CliWrap.Buffered;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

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
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_config.DaemonAutoStart)
        {
            _logger.LogInformation("Daemon auto-start is disabled, skipping");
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
