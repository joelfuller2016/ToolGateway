using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ToolGateway.Plugins.AiCounsel;

/// <summary>
/// Service that invokes the ai-counsel Python MCP server for multi-model deliberation.
/// Runs deliberations by spawning the Python server as a subprocess with JSON I/O.
/// </summary>
public sealed class AiCounselService : IDisposable
{
    private readonly ILogger<AiCounselService> _logger;
    private readonly AiCounselConfig _config;
    private readonly HttpClient _httpClient;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public AiCounselService(ILogger<AiCounselService> logger, IOptions<AiCounselConfig> config)
    {
        _logger = logger;
        _config = config.Value;
        _httpClient = new HttpClient
        {
            BaseAddress = new Uri(_config.ZeroRouterUrl.TrimEnd('/')),
            Timeout = TimeSpan.FromSeconds(10)
        };
    }

    /// <summary>
    /// Checks if ZeroRouter is healthy (required for deliberation models).
    /// </summary>
    public async Task<bool> IsZeroRouterAvailableAsync(CancellationToken ct = default)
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

    /// <summary>
    /// Checks if the ai-counsel Python installation is valid.
    /// </summary>
    public bool IsInstalled()
    {
        var serverPath = Path.Combine(_config.LocalPath ?? "", "server.py");
        var pythonPath = _config.PythonPath;
        return File.Exists(serverPath) && File.Exists(pythonPath);
    }

    /// <summary>
    /// Runs a deliberation by invoking the Python CLI wrapper.
    /// Uses: python -m cli deliberate --question "..." --mode quick --rounds 2 --json
    /// </summary>
    public async Task<string> DeliberateAsync(
        string question,
        string mode = "quick",
        int rounds = 2,
        string? workingDirectory = null,
        IReadOnlyList<(string adapter, string model)>? participants = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!_config.Enabled) throw new InvalidOperationException("AI Counsel is disabled; enable it explicitly after evaluation.");
        if (rounds < 1 || rounds > Math.Clamp(_config.MaxRounds, 1, 5))
            throw new InvalidOperationException("Requested rounds exceed the deliberation budget.");
        if (participants is not { Count: > 0 } || participants.Count > Math.Clamp(_config.MaxParticipants, 1, 4) ||
            participants.Any(p => string.IsNullOrWhiteSpace(p.adapter) || string.IsNullOrWhiteSpace(p.model) ||
                p.adapter.Contains(',') || p.adapter.Contains(':') || p.model.Contains(',')))
            throw new InvalidOperationException("Deliberation requires explicit adapter/model participants within the configured budget.");
        var localPath = _config.LocalPath ?? throw new InvalidOperationException("LocalPath not configured");
        var pythonPath = _config.PythonPath;

        var args = new List<string>
        {
            "-m", "cli", "deliberate",
            "--question", question,
            "--mode", mode,
            "--rounds", rounds.ToString(),
            "--json"
        };

        if (workingDirectory is not null)
        {
            args.AddRange(["--working-directory", workingDirectory]);
        }

        if (participants is { Count: > 0 })
        {
            var participantStrs = participants.Select(p => $"{p.adapter}:{p.model}");
            args.AddRange(["--participants", string.Join(",", participantStrs)]);
        }

        _logger.LogInformation("Starting deliberation: mode={Mode}, rounds={Rounds}, question={Question}",
            mode, rounds, question[..Math.Min(80, question.Length)]);

        var psi = new ProcessStartInfo
        {
            FileName = pythonPath,
            WorkingDirectory = localPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        psi.Environment["PYTHONPATH"] = localPath;

        // Prevent "nested session" errors when invoked from within Claude Code
        psi.Environment.Remove("CLAUDECODE");

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start ai-counsel process");

        // Read stdout and stderr concurrently to prevent deadlock.
        // If we read them sequentially, a full stderr buffer blocks the process
        // from writing stdout, causing an indefinite hang.
        var timeoutSeconds = Math.Clamp(_config.TimeoutSeconds, 1, 600);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cts.Token);
        var stderrTask = process.StandardError.ReadToEndAsync(cts.Token);

        await AwaitOwnedProcessAsync(OutputAndExitAsync(), () => process.Kill(entireProcessTree: true), timeoutSeconds, _logger, ct);

        async Task OutputAndExitAsync()
        {
            await Task.WhenAll(stdoutTask, stderrTask);
            await process.WaitForExitAsync(cts.Token);
        }

        var stdout = stdoutTask.Result;
        var stderr = stderrTask.Result;

        if (process.ExitCode != 0)
        {
            _logger.LogError("ai-counsel exited with code {Code}: {Stderr}", process.ExitCode, Truncate(stderr, 1000));
            throw new InvalidOperationException($"ai-counsel failed (exit {process.ExitCode}): {Truncate(stderr, 2000)}");
        }

        _logger.LogInformation("Deliberation completed successfully ({Bytes} bytes output)", stdout.Length);
        return stdout;
    }

    /// <summary>
    /// Waits for an owned process's output and exit. When the wait is cancelled, by the caller or at the deadline, the
    /// process tree is ended, then the caller's cancellation or a <see cref="TimeoutException"/> is reported. A failure
    /// to end the tree (any exception <see cref="Process.Kill(bool)"/> documents) is logged and never replaces either.
    /// </summary>
    internal static async Task AwaitOwnedProcessAsync(
        Task completion, Action endProcessTree, int timeoutSeconds, ILogger logger, CancellationToken ct)
    {
        try
        {
            await completion;
        }
        catch (OperationCanceledException)
        {
            // This process belongs to this request; cancellation must not leave it running.
            try
            {
                endProcessTree();
            }
            catch (Exception ex) when (ex is Win32Exception or AggregateException or InvalidOperationException or NotSupportedException)
            {
                logger.LogWarning(ex, "Could not end the ai-counsel process tree after the deliberation was cancelled or timed out");
            }

            if (ct.IsCancellationRequested) throw;
            throw new TimeoutException($"ai-counsel deliberation timed out after {timeoutSeconds}s.");
        }
    }

    public void Dispose() => _httpClient.Dispose();

    private static string Truncate(string? text, int maxLength)
    {
        if (text is null) return "";
        return text.Length <= maxLength ? text : text[..maxLength] + "...";
    }
}
