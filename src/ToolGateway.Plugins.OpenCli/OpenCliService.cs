using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CliWrap;
using CliWrap.Buffered;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ToolGateway.Plugins.OpenCli.Models;

namespace ToolGateway.Plugins.OpenCli;

/// <summary>
/// Core service for interacting with the OpenCLI tool and daemon.
/// Handles command execution, daemon communication, and repository management.
/// </summary>
public sealed partial class OpenCliService : IDisposable
{
    private readonly ILogger<OpenCliService> _logger;
    private readonly OpenCliConfig _config;
    private readonly HttpClient _httpClient;

    /// <summary>Allowlist pattern for site/command names: alphanumeric, hyphens, underscores, dots only.</summary>
    [GeneratedRegex(@"^[a-zA-Z0-9_\-\.]+$")]
    private static partial Regex SafeIdentifierRegex();

    /// <summary>Allowlist pattern for CLI arguments: alphanumeric, hyphens, underscores, dots, slashes, colons, equals, spaces, at-signs, commas.</summary>
    [GeneratedRegex(@"^[a-zA-Z0-9_\-\./:\\= @,\+\*\?\#\[\]]+$")]
    private static partial Regex SafeArgRegex();

    /// <summary>
    /// Validates CLI arguments for shell metacharacters that could indicate injection.
    /// Returns the first invalid arg, or null if all args are valid.
    /// </summary>
    private static string? ValidateArgs(IReadOnlyList<string> args)
    {
        foreach (var arg in args)
        {
            if (string.IsNullOrEmpty(arg))
                continue;

            if (!SafeArgRegex().IsMatch(arg))
                return arg;
        }

        return null;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public OpenCliService(ILogger<OpenCliService> logger, IOptions<OpenCliConfig> config)
    {
        _logger = logger;
        _config = config.Value;
        _httpClient = new HttpClient
        {
            BaseAddress = new Uri($"http://localhost:{_config.DaemonPort}"),
            Timeout = TimeSpan.FromSeconds(10)
        };
        _httpClient.DefaultRequestHeaders.Add("X-OpenCLI", "1");
    }

    /// <summary>
    /// Retrieves the current daemon status via its HTTP endpoint.
    /// </summary>
    public async Task<DaemonStatus> GetStatusAsync(CancellationToken ct = default)
    {
        try
        {
            var response = await _httpClient.GetAsync("/status", ct);
            response.EnsureSuccessStatusCode();

            var json = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            return new DaemonStatus(
                IsRunning: true,
                ExtensionConnected: root.TryGetProperty("extensionConnected", out var ext) && ext.GetBoolean(),
                PendingCommands: root.TryGetProperty("pendingCommands", out var pc) ? pc.GetInt32()
                    : root.TryGetProperty("pending", out var p) ? p.GetInt32() : 0,
                Port: _config.DaemonPort,
                ProcessId: root.TryGetProperty("processId", out var pid) ? pid.GetInt32() : null,
                Uptime: root.TryGetProperty("uptime", out var up) ? TimeSpan.FromSeconds(up.GetDouble()) : null);
        }
        catch (HttpRequestException)
        {
            // Daemon not running - this is expected, don't log full stack trace
            _logger.LogDebug("OpenCLI daemon not reachable on port {Port}", _config.DaemonPort);
            return new DaemonStatus(
                IsRunning: false,
                ExtensionConnected: false,
                PendingCommands: 0,
                Port: _config.DaemonPort,
                ProcessId: null,
                Uptime: null);
        }
    }

    /// <summary>
    /// Lists all available OpenCLI commands by running <c>opencli list -f json</c>.
    /// </summary>
    public async Task<IReadOnlyList<OpenCliCommandInfo>> ListCommandsAsync(CancellationToken ct = default)
    {
        var result = await RunCliStructuredAsync(["list", "-f", "json"], ct);

        if (result.ExitCode != 0)
        {
            _logger.LogWarning("opencli list failed with exit code {ExitCode}: {Error}", result.ExitCode, result.Output);
            return [];
        }

        try
        {
            var commands = JsonSerializer.Deserialize<List<OpenCliCommandInfo>>(result.Output, JsonOptions);
            return commands ?? [];
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Failed to parse opencli list output");
            return [];
        }
    }

    /// <summary>
    /// Executes an OpenCLI command against a target site.
    /// Site and command names are validated against an allowlist to prevent injection.
    /// </summary>
    public async Task<RunCommandResult> RunCommandAsync(RunCommandRequest request, CancellationToken ct = default)
    {
        // SECURITY: Validate site and command against allowlist to prevent shell injection
        if (!SafeIdentifierRegex().IsMatch(request.Site))
            return new RunCommandResult($"Invalid site name: {request.Site}", -1, null);

        if (!SafeIdentifierRegex().IsMatch(request.Command))
            return new RunCommandResult($"Invalid command name: {request.Command}", -1, null);

        // SECURITY: Validate args for shell metacharacters (defense-in-depth)
        var invalidArg = ValidateArgs(request.Args);
        if (invalidArg is not null)
        {
            _logger.LogWarning("Rejected CLI argument at position {Index} due to invalid characters", Array.IndexOf(request.Args, invalidArg));
            return new RunCommandResult("One or more arguments contain invalid characters.", -1, null);
        }

        var validFormats = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "json", "yaml", "table", "csv", "md" };
        var format = validFormats.Contains(request.Format) ? request.Format : "json";

        // Build structured arguments to prevent injection
        var cliArgs = new List<string> { request.Site, request.Command };
        cliArgs.AddRange(request.Args);
        cliArgs.Add("-f");
        cliArgs.Add(format);

        var result = await RunCliStructuredAsync(cliArgs, ct);

        JsonElement? parsedData = null;
        if (result.ExitCode == 0 && string.Equals(request.Format, "json", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                parsedData = JsonDocument.Parse(result.Output).RootElement.Clone();
            }
            catch (JsonException)
            {
                _logger.LogDebug("Command output was not valid JSON despite json format being requested");
            }
        }

        return new RunCommandResult(result.Output, result.ExitCode, parsedData);
    }

    /// <summary>
    /// Explores a website and generates an OpenCLI manifest for it.
    /// URL and site name are validated to prevent shell injection.
    /// </summary>
    public async Task<ExploreResult> ExploreAsync(ExploreRequest request, CancellationToken ct = default)
    {
        // SECURITY: Validate URL format and site name
        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != "http" && uri.Scheme != "https"))
        {
            return new ExploreResult("Invalid URL: must be http or https", [], [], "error");
        }

        if (!SafeIdentifierRegex().IsMatch(request.SiteName))
        {
            return new ExploreResult($"Invalid site name: {request.SiteName}", [], [], "error");
        }

        var cliArgs = new List<string> { "explore", request.Url, "--site", request.SiteName };
        var result = await RunCliStructuredAsync(cliArgs, ct);

        if (result.ExitCode != 0)
        {
            _logger.LogWarning("opencli explore failed with exit code {ExitCode}", result.ExitCode);
            return new ExploreResult(
                Manifest: result.Output,
                Endpoints: [],
                Capabilities: [],
                AuthStrategy: "unknown");
        }

        try
        {
            using var doc = JsonDocument.Parse(result.Output);
            var root = doc.RootElement;

            var endpoints = root.TryGetProperty("endpoints", out var ep)
                ? ep.EnumerateArray().Select(e => e.GetString() ?? string.Empty).ToList()
                : [];

            var capabilities = root.TryGetProperty("capabilities", out var cap)
                ? cap.EnumerateArray().Select(c => c.GetString() ?? string.Empty).ToList()
                : [];

            var auth = root.TryGetProperty("authStrategy", out var authEl)
                ? authEl.GetString() ?? "none"
                : "none";

            var manifest = root.TryGetProperty("manifest", out var man)
                ? man.GetRawText()
                : result.Output;

            return new ExploreResult(manifest, endpoints, capabilities, auth);
        }
        catch (JsonException)
        {
            return new ExploreResult(
                Manifest: result.Output,
                Endpoints: [],
                Capabilities: [],
                AuthStrategy: "unknown");
        }
    }

    /// <summary>
    /// Updates the local OpenCLI repository by running git pull --ff-only followed by npm install --production.
    /// </summary>
    public async Task<string> UpdateFromGitAsync(CancellationToken ct = default)
    {
        var repoPath = _config.LocalPath ?? throw new InvalidOperationException("LocalPath is not configured");
        var output = new StringBuilder();

        // git pull --ff-only origin main
        try
        {
            var gitResult = await Cli.Wrap("git")
                .WithArguments(["pull", "--ff-only", "origin", "main"])
                .WithWorkingDirectory(repoPath)
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            output.AppendLine("[git pull]");
            output.AppendLine(gitResult.StandardOutput);
            if (!string.IsNullOrWhiteSpace(gitResult.StandardError))
                output.AppendLine(gitResult.StandardError);

            if (gitResult.ExitCode != 0)
            {
                output.AppendLine($"[git pull] FAILED with exit code {gitResult.ExitCode}");
                return output.ToString();
            }
        }
        catch (Exception ex)
        {
            output.AppendLine($"[git pull] Error: {ex.Message}");
            return output.ToString();
        }

        // npm install --production
        try
        {
            var npmResult = await Cli.Wrap("cmd.exe")
                .WithArguments(["/c", "npm install --production"])
                .WithWorkingDirectory(repoPath)
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            output.AppendLine("[npm install]");
            output.AppendLine(npmResult.StandardOutput);
            if (!string.IsNullOrWhiteSpace(npmResult.StandardError))
                output.AppendLine(npmResult.StandardError);

            if (npmResult.ExitCode != 0)
                output.AppendLine($"[npm install] FAILED with exit code {npmResult.ExitCode}");
        }
        catch (Exception ex)
        {
            output.AppendLine($"[npm install] Error: {ex.Message}");
        }

        return output.ToString();
    }

    /// <summary>
    /// Retrieves daemon log output from its HTTP endpoint.
    /// </summary>
    public async Task<string> GetLogsAsync(CancellationToken ct = default)
    {
        try
        {
            var response = await _httpClient.GetAsync("/logs", ct);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(ct);
        }
        catch (HttpRequestException)
        {
            return "Daemon not connected";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to retrieve daemon logs");
            return $"Error: {ex.Message}";
        }
    }

    /// <summary>
    /// Checks whether the opencli CLI is installed and attempts global installation if not found.
    /// </summary>
    public async Task<bool> EnsureInstalledAsync(CancellationToken ct = default)
    {
        // Check if opencli is available
        try
        {
            var result = await Cli.Wrap("cmd.exe")
                .WithArguments(["/c", "opencli --version"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            if (result.ExitCode == 0)
            {
                _logger.LogInformation("OpenCLI is installed: {Version}", result.StandardOutput.Trim());
                return true;
            }
        }
        catch
        {
            _logger.LogDebug("opencli not found on PATH, attempting installation");
        }

        // Attempt global install
        try
        {
            var installResult = await Cli.Wrap("cmd.exe")
                .WithArguments(["/c", "npm install -g @jackwener/opencli"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            if (installResult.ExitCode == 0)
            {
                _logger.LogInformation("OpenCLI installed successfully via npm");
                return true;
            }

            _logger.LogError("Failed to install OpenCLI: {Error}", installResult.StandardError);
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to install OpenCLI");
            return false;
        }
    }

    /// <summary>
    /// Runs an opencli command using structured arguments (safe from injection).
    /// Each argument is passed individually to CliWrap's argument builder.
    /// </summary>
    internal async Task<(string Output, int ExitCode)> RunCliStructuredAsync(
        IReadOnlyList<string> args, CancellationToken ct = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(_config.CommandTimeoutSeconds));

        try
        {
            var result = await Cli.Wrap("cmd.exe")
                .WithArguments(a =>
                {
                    a.Add("/c");
                    a.Add("opencli");
                    foreach (var arg in args)
                        a.Add(arg);
                })
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(timeoutCts.Token);

            // Return stdout for data, include stderr as supplementary info
            var output = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(result.StandardOutput))
                output.Append(result.StandardOutput);
            if (!string.IsNullOrWhiteSpace(result.StandardError) && result.ExitCode != 0)
            {
                if (output.Length > 0) output.AppendLine();
                output.Append("[stderr] ").Append(result.StandardError);
            }

            return (output.ToString().Trim(), result.ExitCode);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            _logger.LogWarning("OpenCLI command timed out after {Timeout}s: opencli {Args}",
                _config.CommandTimeoutSeconds, string.Join(' ', args));
            return ($"Command timed out after {_config.CommandTimeoutSeconds} seconds", -1);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to execute opencli command: {Args}", string.Join(' ', args));
            return ($"Execution error: {ex.Message}", -1);
        }
    }

    /// <summary>
    /// Runs an opencli command with the configured timeout using CliWrap.
    /// Used internally for simple commands like 'list -f json'.
    /// </summary>
    internal async Task<(string Output, int ExitCode)> RunCliAsync(string args, CancellationToken ct = default)
    {
        // Split simple internal args and delegate to structured method
        var argList = args.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        return await RunCliStructuredAsync(argList, ct);
    }

    /// <summary>Disposes the HTTP client used for daemon communication.</summary>
    public void Dispose()
    {
        _httpClient.Dispose();
    }
}
