using CliWrap;
using CliWrap.Buffered;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Plugins.RxResume.Models;

namespace ToolGateway.Plugins.RxResume;

/// <summary>
/// Background service managing the RxResume Docker Compose stack lifecycle.
/// Generates compose file, pulls images, starts stack, health-polls, and auto-restarts.
/// </summary>
public sealed class RxResumeComposeDaemon : BackgroundService
{
    private readonly ILogger<RxResumeComposeDaemon> _logger;
    private readonly RxResumeConfig _config;
    private readonly HttpClient _healthClient;
    private int _consecutiveFailures;

    public bool IsRunning { get; private set; }
    public bool DockerAvailable { get; private set; }
    public string? LastError { get; private set; }
    public int RunningContainers { get; private set; }

    private string ComposeFilePath => Path.Combine(_config.DataDir, "compose.yml");

    public RxResumeComposeDaemon(ILogger<RxResumeComposeDaemon> logger, IOptions<RxResumeConfig> config)
    {
        _logger = logger;
        _config = config.Value;
        _healthClient = new HttpClient
        {
            BaseAddress = new Uri($"http://localhost:{_config.HostPort}"),
            Timeout = TimeSpan.FromSeconds(10)
        };
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!PluginAutoStart.ShouldStart(_config.Enabled, _config.ContainerAutoStart))
        {
            _logger.LogInformation("RxResume auto-start is disabled (plugin disabled or ContainerAutoStart off)");
            return;
        }

        if (!await IsDockerAvailableAsync(stoppingToken))
        {
            LastError = "Docker is not available.";
            _logger.LogError("{Error}", LastError);
            return;
        }

        DockerAvailable = true;

        if (!Directory.Exists(_config.DataDir))
        {
            Directory.CreateDirectory(_config.DataDir);
            _logger.LogInformation("Created data directory: {DataDir}", _config.DataDir);
        }

        GenerateComposeFile();

        if (_config.PullOnStart)
            await PullImagesAsync(stoppingToken);

        await StartStackAsync(stoppingToken);

        // Health polling
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await timer.WaitForNextTickAsync(stoppingToken); }
            catch (OperationCanceledException) { break; }

            if (!await IsHealthyAsync(stoppingToken))
            {
                _consecutiveFailures++;
                IsRunning = false;
                if (_consecutiveFailures <= 3)
                {
                    _logger.LogWarning("RxResume health check failed (attempt {Attempt}/3)", _consecutiveFailures);
                    await RestartStackAsync(stoppingToken);
                }
                else if (_consecutiveFailures == 4)
                {
                    _logger.LogWarning("RxResume stack repeatedly unhealthy. Use /api/rxresume/status to diagnose.");
                }
            }
            else
            {
                if (_consecutiveFailures > 0)
                    _logger.LogInformation("RxResume recovered after {Failures} failure(s)", _consecutiveFailures);
                _consecutiveFailures = 0;
                IsRunning = true;
            }
        }
    }

    public async Task RestartAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("Restarting RxResume stack");
        await StopStackAsync(ct);
        await Task.Delay(3000, ct);
        await StartStackAsync(ct);
    }

    public ComposeStatus GetStatus() => new(
        IsRunning: IsRunning,
        HostPort: _config.HostPort,
        ContainerCount: RunningContainers,
        AppContainerState: IsRunning ? "running" : "stopped",
        Error: LastError);

    public async Task<string> GetLogsAsync(int tail = 100, CancellationToken ct = default)
    {
        try
        {
            var result = await RunComposeAsync(["logs", "--tail", tail.ToString()], ct);
            return result.StandardOutput + result.StandardError;
        }
        catch (Exception ex)
        {
            return $"Failed to get logs: {ex.Message}";
        }
    }

    // ── Compose file generation ──────────────────────────────

    private void GenerateComposeFile()
    {
        var appUrl = $"http://localhost:{_config.HostPort}";
        var compose = $"""
            name: {_config.ComposeProjectName}

            services:
              postgres:
                image: postgres:16-alpine
                restart: unless-stopped
                environment:
                  POSTGRES_DB: postgres
                  POSTGRES_USER: postgres
                  POSTGRES_PASSWORD: "{_config.PostgresPassword}"
                volumes:
                  - postgres_data:/var/lib/postgresql/data
                healthcheck:
                  test: ["CMD", "pg_isready", "-U", "postgres"]
                  start_period: 10s
                  interval: 30s
                  timeout: 10s
                  retries: 3

              browserless:
                image: ghcr.io/browserless/chromium:latest
                restart: unless-stopped
                environment:
                  QUEUED: "10"
                  HEALTH: "true"
                  CONCURRENT: "5"
                  TOKEN: "{_config.BrowserlessToken}"
                healthcheck:
                  test: ["CMD", "curl", "-f", "http://localhost:3000/pressure?token={_config.BrowserlessToken}"]
                  interval: 10s
                  timeout: 5s
                  retries: 10

              seaweedfs:
                image: chrislusf/seaweedfs:latest
                restart: unless-stopped
                command: server -s3 -filer -dir=/data -ip=0.0.0.0
                environment:
                  AWS_ACCESS_KEY_ID: seaweedfs
                  AWS_SECRET_ACCESS_KEY: seaweedfs
                volumes:
                  - seaweedfs_data:/data
                healthcheck:
                  test: ["CMD", "wget", "-q", "-O", "/dev/null", "http://localhost:8888"]
                  start_period: 10s
                  interval: 30s
                  timeout: 10s
                  retries: 3

              seaweedfs_create_bucket:
                image: quay.io/minio/mc:latest
                restart: on-failure
                entrypoint: >
                  /bin/sh -c "
                    sleep 5;
                    mc alias set seaweedfs http://seaweedfs:8333 seaweedfs seaweedfs;
                    mc mb seaweedfs/reactive-resume;
                    exit 0;
                  "
                depends_on:
                  seaweedfs:
                    condition: service_healthy

              app:
                image: {_config.AppImage}
                restart: unless-stopped
                environment:
                  TZ: Etc/UTC
                  NODE_ENV: production
                  APP_URL: "{appUrl}"
                  PRINTER_APP_URL: "http://app:3000"
                  PRINTER_ENDPOINT: "ws://browserless:3000?token={_config.BrowserlessToken}"
                  DATABASE_URL: "postgresql://postgres:{_config.PostgresPassword}@postgres:5432/postgres"
                  AUTH_SECRET: "{_config.AuthSecret}"
                  S3_ACCESS_KEY_ID: seaweedfs
                  S3_SECRET_ACCESS_KEY: seaweedfs
                  S3_ENDPOINT: "http://seaweedfs:8333"
                  S3_BUCKET: reactive-resume
                  S3_FORCE_PATH_STYLE: "true"
                volumes:
                  - app_data:/app/data
                ports:
                  - "{_config.HostPort}:{_config.ContainerPort}"
                depends_on:
                  postgres:
                    condition: service_healthy
                  browserless:
                    condition: service_healthy
                  seaweedfs_create_bucket:
                    condition: service_completed_successfully
                healthcheck:
                  test: ["CMD", "curl", "-f", "http://localhost:3000/api/health"]
                  start_period: 15s
                  interval: 30s
                  timeout: 10s
                  retries: 3

            volumes:
              postgres_data:
              seaweedfs_data:
              app_data:
            """;

        File.WriteAllText(ComposeFilePath, compose);
        _logger.LogInformation("Generated compose file at {Path}", ComposeFilePath);
    }

    // ── Docker Compose operations ────────────────────────────

    private async Task<bool> IsDockerAvailableAsync(CancellationToken ct)
    {
        try
        {
            var result = await Cli.Wrap("docker")
                .WithArguments(["compose", "version"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);
            return result.ExitCode == 0;
        }
        catch { return false; }
    }

    private async Task PullImagesAsync(CancellationToken ct)
    {
        _logger.LogInformation("Pulling RxResume images...");
        try
        {
            await RunComposeAsync(["pull"], ct, timeoutSeconds: 600);
            _logger.LogInformation("Images pulled successfully");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Image pull failed (will use cached)");
        }
    }

    private async Task StartStackAsync(CancellationToken ct)
    {
        try
        {
            _logger.LogInformation("Starting RxResume stack on port {Port}", _config.HostPort);
            var result = await RunComposeAsync(["up", "-d", "--wait"], ct, timeoutSeconds: 180);

            if (result.ExitCode == 0)
            {
                IsRunning = true;
                LastError = null;
                _logger.LogInformation("RxResume stack started");
                await UpdateContainerCount(ct);
                await WaitForReadyAsync(ct);
            }
            else
            {
                LastError = $"Stack start failed (exit {result.ExitCode}): {result.StandardError}";
                _logger.LogError("{Error}", LastError);
            }
        }
        catch (Exception ex)
        {
            LastError = $"Failed to start stack: {ex.Message}";
            _logger.LogError(ex, "Failed to start RxResume stack");
        }
    }

    private async Task StopStackAsync(CancellationToken ct)
    {
        try
        {
            await RunComposeAsync(["down"], ct);
            IsRunning = false;
            RunningContainers = 0;
            _logger.LogInformation("RxResume stack stopped");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error stopping RxResume stack");
        }
    }

    private async Task RestartStackAsync(CancellationToken ct)
    {
        try
        {
            var result = await RunComposeAsync(["restart"], ct, timeoutSeconds: 120);
            if (result.ExitCode == 0)
            {
                IsRunning = true;
                _logger.LogInformation("RxResume stack restarted");
                await WaitForReadyAsync(ct);
            }
            else
            {
                await StartStackAsync(ct);
            }
        }
        catch
        {
            await StartStackAsync(ct);
        }
    }

    private async Task WaitForReadyAsync(CancellationToken ct)
    {
        for (var i = 0; i < 18; i++) // up to 90 seconds
        {
            await Task.Delay(5000, ct);
            if (await IsHealthyAsync(ct))
            {
                _logger.LogInformation("RxResume is ready");
                return;
            }
        }
        _logger.LogWarning("RxResume did not become healthy within 90 seconds");
    }

    private async Task<bool> IsHealthyAsync(CancellationToken ct)
    {
        try
        {
            var response = await _healthClient.GetAsync("/api/health", ct);
            return response.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    private async Task UpdateContainerCount(CancellationToken ct)
    {
        try
        {
            var result = await RunComposeAsync(["ps", "--format", "json", "-q"], ct);
            RunningContainers = result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        }
        catch { RunningContainers = 0; }
    }

    private async Task<BufferedCommandResult> RunComposeAsync(string[] args, CancellationToken ct, int timeoutSeconds = 60)
    {
        var fullArgs = new List<string> { "compose", "-f", ComposeFilePath.Replace('\\', '/'), "-p", _config.ComposeProjectName };
        fullArgs.AddRange(args);

        return await Cli.Wrap("docker")
            .WithArguments(fullArgs)
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync(ct);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("RxResume plugin shutting down (stack left running)");
        await base.StopAsync(cancellationToken);
    }

    public override void Dispose()
    {
        _healthClient.Dispose();
        base.Dispose();
    }
}
