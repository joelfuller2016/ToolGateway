using System.Text.Json;
using CliWrap;
using CliWrap.Buffered;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Plugins.JobOps.Models;

namespace ToolGateway.Plugins.JobOps;

/// <summary>
/// Background service that manages the job-ops Docker container lifecycle.
/// Handles image pulling, container creation, health polling, and automatic restarts.
/// </summary>
public sealed class JobOpsDockerDaemon : BackgroundService
{
    private readonly ILogger<JobOpsDockerDaemon> _logger;
    private readonly JobOpsConfig _config;
    private readonly HttpClient _healthClient;

    private string? _containerId;
    private int _consecutiveFailures;

    /// <summary>Whether the Docker container is currently running.</summary>
    public bool IsRunning { get; private set; }

    /// <summary>The container ID if running, null otherwise.</summary>
    public string? ContainerId => _containerId;

    /// <summary>Whether Docker is available on this system.</summary>
    public bool DockerAvailable { get; private set; }

    /// <summary>Error from the most recent operation, or null.</summary>
    public string? LastError { get; private set; }

    public JobOpsDockerDaemon(ILogger<JobOpsDockerDaemon> logger, IOptions<JobOpsConfig> config)
    {
        _logger = logger;
        _config = config.Value;
        _healthClient = new HttpClient
        {
            BaseAddress = new Uri($"http://localhost:{_config.HostPort}"),
            Timeout = TimeSpan.FromSeconds(5)
        };
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!PluginAutoStart.ShouldStart(_config.Enabled, _config.ContainerAutoStart))
        {
            _logger.LogInformation("JobOps container auto-start is disabled (plugin disabled or ContainerAutoStart off)");
            return;
        }

        // Check Docker is available
        if (!await IsDockerAvailableAsync(stoppingToken))
        {
            LastError = "Docker is not available. Install Docker Desktop or ensure the Docker daemon is running.";
            _logger.LogError("{Error}", LastError);
            return;
        }

        DockerAvailable = true;

        // Ensure data directory exists
        if (!Directory.Exists(_config.DataDir))
        {
            Directory.CreateDirectory(_config.DataDir);
            _logger.LogInformation("Created data directory: {DataDir}", _config.DataDir);
        }

        // Pull latest image if configured
        if (_config.PullOnStart)
        {
            await PullImageAsync(stoppingToken);
        }

        // Check if container already running
        var existing = await GetExistingContainerAsync(stoppingToken);
        if (existing is not null)
        {
            _containerId = existing;
            if (await IsContainerHealthyAsync(stoppingToken))
            {
                IsRunning = true;
                _logger.LogInformation("JobOps container already running: {ContainerId}", _containerId);
            }
            else
            {
                _logger.LogWarning("JobOps container exists but not healthy, restarting");
                await RestartContainerAsync(stoppingToken);
            }
        }
        else
        {
            await StartContainerAsync(stoppingToken);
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

            if (!await IsContainerHealthyAsync(stoppingToken))
            {
                _consecutiveFailures++;
                IsRunning = false;

                if (_consecutiveFailures <= 3)
                {
                    _logger.LogWarning("JobOps health check failed (attempt {Attempt}/3), restarting",
                        _consecutiveFailures);
                    await RestartContainerAsync(stoppingToken);
                }
                else if (_consecutiveFailures == 4)
                {
                    _logger.LogWarning("JobOps container repeatedly unhealthy. Use /api/jobops/status to diagnose.");
                }
            }
            else
            {
                if (_consecutiveFailures > 0)
                    _logger.LogInformation("JobOps container recovered after {Failures} failure(s)", _consecutiveFailures);
                _consecutiveFailures = 0;
                IsRunning = true;
            }
        }
    }

    /// <summary>Restarts the container by stopping and starting it.</summary>
    public async Task RestartAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("Restarting JobOps container");
        await StopContainerAsync(ct);
        await Task.Delay(2000, ct);
        await StartContainerAsync(ct);
    }

    /// <summary>Gets the current container status.</summary>
    public ContainerStatus GetStatus() => new(
        IsRunning: IsRunning,
        HostPort: _config.HostPort,
        ContainerId: _containerId,
        ImageVersion: _config.DockerImage,
        ContainerState: IsRunning ? "running" : "stopped");

    // ── Docker CLI operations ────────────────────────────────

    private async Task<bool> IsDockerAvailableAsync(CancellationToken ct)
    {
        try
        {
            var result = await Cli.Wrap("docker")
                .WithArguments(["info", "--format", "{{.ServerVersion}}"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);
            return result.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private async Task PullImageAsync(CancellationToken ct)
    {
        _logger.LogInformation("Pulling Docker image: {Image}", _config.DockerImage);
        try
        {
            var result = await Cli.Wrap("docker")
                .WithArguments(["pull", _config.DockerImage])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            if (result.ExitCode == 0)
                _logger.LogInformation("Image pulled successfully");
            else
                _logger.LogWarning("Image pull returned exit code {Code}: {Error}", result.ExitCode, result.StandardError);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to pull image (will use cached if available)");
        }
    }

    private async Task<string?> GetExistingContainerAsync(CancellationToken ct)
    {
        try
        {
            var result = await Cli.Wrap("docker")
                .WithArguments(["ps", "-aq", "--filter", $"name={_config.ContainerName}"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            var id = result.StandardOutput.Trim();
            return string.IsNullOrEmpty(id) ? null : id;
        }
        catch
        {
            return null;
        }
    }

    private async Task StartContainerAsync(CancellationToken ct)
    {
        // Remove existing stopped container if present
        var existing = await GetExistingContainerAsync(ct);
        if (existing is not null)
        {
            await Cli.Wrap("docker")
                .WithArguments(["rm", "-f", _config.ContainerName])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);
        }

        var args = new List<string>
        {
            "run", "-d",
            "--name", _config.ContainerName,
            "-p", $"{_config.HostPort}:{_config.ContainerPort}",
            "-v", $"{_config.DataDir.Replace('\\', '/')}:/app/data",
            "-e", $"PORT={_config.ContainerPort}",
            "-e", "NODE_ENV=production",
            "--restart", "unless-stopped"
        };

        // Pass env file if configured
        if (!string.IsNullOrWhiteSpace(_config.EnvFilePath) && File.Exists(_config.EnvFilePath))
        {
            args.AddRange(["--env-file", _config.EnvFilePath]);
        }

        // Pass basic auth if configured
        if (!string.IsNullOrWhiteSpace(_config.BasicAuthUser))
        {
            args.AddRange(["-e", $"BASIC_AUTH_USER={_config.BasicAuthUser}"]);
        }
        if (!string.IsNullOrWhiteSpace(_config.BasicAuthPassword))
        {
            args.AddRange(["-e", $"BASIC_AUTH_PASSWORD={_config.BasicAuthPassword}"]);
        }

        // Add health check
        args.AddRange([
            "--health-cmd", $"curl -f http://localhost:{_config.ContainerPort}/health || exit 1",
            "--health-interval", "30s",
            "--health-timeout", "10s",
            "--health-retries", "3",
            "--health-start-period", "10s"
        ]);

        args.Add(_config.DockerImage);

        try
        {
            _logger.LogInformation("Starting JobOps container on port {Port}", _config.HostPort);
            var result = await Cli.Wrap("docker")
                .WithArguments(args)
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            if (result.ExitCode == 0)
            {
                var trimmed = result.StandardOutput.Trim();
                _containerId = trimmed.Length > 0 ? trimmed[..Math.Min(12, trimmed.Length)] : null;
                IsRunning = true;
                LastError = null;
                _logger.LogInformation("JobOps container started: {ContainerId}", _containerId);

                // Wait for container to be ready
                await WaitForReadyAsync(ct);
            }
            else
            {
                LastError = $"Container start failed (exit {result.ExitCode}): {result.StandardError}";
                _logger.LogError("{Error}", LastError);
            }
        }
        catch (Exception ex)
        {
            LastError = $"Failed to start container: {ex.Message}";
            _logger.LogError(ex, "Failed to start JobOps container");
        }
    }

    private async Task WaitForReadyAsync(CancellationToken ct)
    {
        // Wait up to 60s for the container to become healthy
        for (var i = 0; i < 12; i++)
        {
            await Task.Delay(5000, ct);
            if (await IsContainerHealthyAsync(ct))
            {
                _logger.LogInformation("JobOps container is ready");
                return;
            }
        }

        _logger.LogWarning("JobOps container did not become healthy within 60 seconds");
    }

    private async Task StopContainerAsync(CancellationToken ct)
    {
        try
        {
            await Cli.Wrap("docker")
                .WithArguments(["stop", _config.ContainerName])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            IsRunning = false;
            _logger.LogInformation("JobOps container stopped");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error stopping JobOps container");
        }
    }

    private async Task RestartContainerAsync(CancellationToken ct)
    {
        try
        {
            var result = await Cli.Wrap("docker")
                .WithArguments(["restart", _config.ContainerName])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            if (result.ExitCode == 0)
            {
                IsRunning = true;
                _logger.LogInformation("JobOps container restarted");
                await WaitForReadyAsync(ct);
            }
            else
            {
                // Container might not exist, try full start
                await StartContainerAsync(ct);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error restarting container, attempting fresh start");
            await StartContainerAsync(ct);
        }
    }

    private async Task<bool> IsContainerHealthyAsync(CancellationToken ct)
    {
        try
        {
            var response = await _healthClient.GetAsync("/health", ct);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        // Don't stop the container on plugin shutdown — it has its own restart policy
        _logger.LogInformation("JobOps plugin shutting down (container left running)");
        await base.StopAsync(cancellationToken);
    }

    public override void Dispose()
    {
        _healthClient.Dispose();
        base.Dispose();
    }
}
