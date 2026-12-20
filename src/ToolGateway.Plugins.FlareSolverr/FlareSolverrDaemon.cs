using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;

namespace ToolGateway.Plugins.FlareSolverr;

/// <summary>
/// Background service that manages the FlareSolverr binary lifecycle.
/// Starts flaresolverr.exe on startup and monitors its health.
/// </summary>
public sealed class FlareSolverrDaemon : BackgroundService
{
    private readonly ILogger<FlareSolverrDaemon> _logger;
    private readonly FlareSolverrConfig _config;
    private Process? _process;
    private readonly object _processLock = new();

    public bool IsRunning => _process is { HasExited: false };
    public string? BinaryPath { get; private set; }
    public string? StartError { get; private set; }

    public FlareSolverrDaemon(ILogger<FlareSolverrDaemon> logger, IOptions<FlareSolverrConfig> config)
    {
        _logger = logger;
        _config = config.Value;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            if (!PluginAutoStart.ShouldStart(_config.Enabled, _config.AutoStart))
            {
                _logger.LogInformation("FlareSolverr auto-start is disabled");
                return;
            }

            BinaryPath = FindBinary();
            if (BinaryPath is null)
            {
                _logger.LogWarning("FlareSolverr binary not found in {Path}. Download from GitHub Releases", _config.LocalPath);
                StartError = $"Binary not found in {_config.LocalPath}. Download flaresolverr_windows_x64.zip from GitHub.";
                return;
            }

            // Check if already running externally
            if (await IsReachableAsync(stoppingToken))
            {
                _logger.LogInformation("FlareSolverr already running at {Url}", _config.BaseUrl);
                return;
            }

            await SpawnAsync(stoppingToken);

            // Health monitor loop
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                if (!IsRunning && !await IsReachableAsync(stoppingToken))
                {
                    _logger.LogWarning("FlareSolverr process exited, restarting...");
                    await SpawnAsync(stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown — don't propagate (prevents host crash)
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "FlareSolverr daemon failed — continuing without FlareSolverr");
            StartError = ex.Message;
            // Don't rethrow — FlareSolverr is non-critical, host must survive
        }
    }

    private async Task SpawnAsync(CancellationToken ct)
    {
        lock (_processLock)
        {
            if (_process is { HasExited: false })
            {
                try { _process.Kill(entireProcessTree: true); } catch { }
            }

            var env = new Dictionary<string, string?>
            {
                ["HEADLESS"] = _config.Headless ? "true" : "false",
                ["LOG_LEVEL"] = "info"
            };

            var psi = new ProcessStartInfo
            {
                FileName = BinaryPath!,
                WorkingDirectory = Path.GetDirectoryName(BinaryPath)!,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            foreach (var (key, value) in env)
                psi.Environment[key] = value;

            try
            {
                _process = Process.Start(psi);
                StartError = null;
                _logger.LogInformation("Started FlareSolverr (PID {Pid}) from {Path}",
                    _process?.Id, BinaryPath);

                // Capture output in background
                if (_process is not null)
                {
                    _ = Task.Run(() => DrainOutput(_process), ct);
                }
            }
            catch (Exception ex)
            {
                StartError = ex.Message;
                _logger.LogError(ex, "Failed to start FlareSolverr");
            }
        }

        // Wait for it to become reachable
        for (var i = 0; i < 20; i++)
        {
            await Task.Delay(500, ct);
            if (await IsReachableAsync(ct))
            {
                _logger.LogInformation("FlareSolverr is ready at {Url}", _config.BaseUrl);
                return;
            }
        }

        _logger.LogWarning("FlareSolverr started but not reachable after 10s");
    }

    public async Task RestartAsync(CancellationToken ct)
    {
        lock (_processLock)
        {
            if (_process is { HasExited: false })
            {
                try { _process.Kill(entireProcessTree: true); } catch { }
                _process = null;
            }
        }

        await SpawnAsync(ct);
    }

    private async Task<bool> IsReachableAsync(CancellationToken ct)
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            var response = await client.GetAsync($"{_config.BaseUrl}/health", ct);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private string? FindBinary()
    {
        if (string.IsNullOrWhiteSpace(_config.LocalPath)) return null;
        if (!Directory.Exists(_config.LocalPath)) return null;

        // Check for flaresolverr.exe in the configured path
        var direct = Path.Combine(_config.LocalPath, "flaresolverr.exe");
        if (File.Exists(direct)) return direct;

        // Check subdirectories (in case extracted with folder structure)
        foreach (var exe in Directory.EnumerateFiles(_config.LocalPath, "flaresolverr.exe", SearchOption.AllDirectories))
            return exe;

        return null;
    }

    private async Task DrainOutput(Process process)
    {
        try
        {
            while (!process.HasExited)
            {
                var line = await process.StandardOutput.ReadLineAsync();
                if (line is not null)
                    _logger.LogDebug("[FlareSolverr] {Line}", line);
            }
        }
        catch { }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_processLock)
        {
            if (_process is { HasExited: false })
            {
                _logger.LogInformation("Stopping FlareSolverr (PID {Pid})", _process.Id);
                try { _process.Kill(entireProcessTree: true); } catch { }
                _process = null;
            }
        }

        await base.StopAsync(cancellationToken);
    }
}
