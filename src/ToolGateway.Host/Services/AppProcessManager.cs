using System.Collections.Concurrent;
using System.Diagnostics;

namespace ToolGateway.Host.Services;

/// <summary>
/// Manages launching and stopping local application processes.
/// Tracks running processes by a string key: "appId" for legacy single-command apps,
/// or "appId:componentId" for multi-component apps.
/// </summary>
public sealed class AppProcessManager : IDisposable
{
    private readonly ConcurrentDictionary<string, ManagedProcess> _processes = new();
    private readonly object _launchLock = new();
    private readonly ILogger<AppProcessManager> _logger;

    public AppProcessManager(ILogger<AppProcessManager> logger) => _logger = logger;

    // --- Legacy single-process methods (key = appId) ---

    public bool IsRunning(int appId) => HasAnyRunning($"{appId}");

    public int? GetPid(int appId)
    {
        var key = $"{appId}";
        if (_processes.TryGetValue(key, out var mp) && !mp.Process.HasExited)
            return mp.Process.Id;
        return null;
    }

    public string GetOutput(int appId)
    {
        // Combine output from all components for this app
        var sb = new System.Text.StringBuilder();
        foreach (var (key, mp) in _processes)
        {
            if (!key.StartsWith($"{appId}:") && key != $"{appId}") continue;
            lock (mp.OutputLock)
            {
                if (mp.Output.Length > 0)
                {
                    if (sb.Length > 0) sb.AppendLine();
                    var label = key.Contains(':') ? key.Split(':')[1] : "main";
                    sb.AppendLine($"=== [{label}] ===");
                    sb.Append(mp.Output);
                }
            }
        }
        return sb.ToString();
    }

    public bool Launch(int appId, string name, string launchCommand, string workingDirectory)
        => LaunchProcess($"{appId}", name, launchCommand, workingDirectory);

    public void Stop(int appId) => StopByPrefix($"{appId}");

    // --- Component-aware methods (key = "appId:componentId") ---

    public bool LaunchComponent(int appId, int componentId, string label, string launchCommand, string workingDirectory)
        => LaunchProcess($"{appId}:{componentId}", label, launchCommand, workingDirectory);

    public void StopComponent(int appId, int componentId)
    {
        var key = $"{appId}:{componentId}";
        StopByKey(key);
    }

    public bool IsComponentRunning(int appId, int componentId)
    {
        var key = $"{appId}:{componentId}";
        return _processes.TryGetValue(key, out var mp) && !mp.Process.HasExited;
    }

    public int? GetComponentPid(int appId, int componentId)
    {
        var key = $"{appId}:{componentId}";
        return _processes.TryGetValue(key, out var mp) && !mp.Process.HasExited ? mp.Process.Id : null;
    }

    /// <summary>Returns true if any process for this app (legacy or any component) is running.</summary>
    public bool HasAnyRunning(int appId)
    {
        foreach (var (key, mp) in _processes)
        {
            if ((key == $"{appId}" || key.StartsWith($"{appId}:")) && !mp.Process.HasExited)
                return true;
        }
        return false;
    }

    /// <summary>Returns list of running component IDs for this app.</summary>
    public List<int> GetRunningComponentIds(int appId)
    {
        var result = new List<int>();
        foreach (var (key, mp) in _processes)
        {
            if (key.StartsWith($"{appId}:") && !mp.Process.HasExited)
            {
                if (int.TryParse(key.Split(':')[1], out var cid))
                    result.Add(cid);
            }
        }
        return result;
    }

    public void StopAll()
    {
        foreach (var key in _processes.Keys.ToList())
            StopByKey(key);
    }

    public void Dispose() => StopAll();

    // --- Internal ---

    private bool HasAnyRunning(string prefix)
    {
        foreach (var (key, mp) in _processes)
        {
            if ((key == prefix || key.StartsWith($"{prefix}:")) && !mp.Process.HasExited)
                return true;
        }
        return false;
    }

    private bool LaunchProcess(string key, string name, string launchCommand, string workingDirectory)
    {
        lock (_launchLock)
        {
            if (_processes.TryGetValue(key, out var existing) && !existing.Process.HasExited)
                return true;

            _processes.TryRemove(key, out _);
        }

        try
        {
            var isWindows = OperatingSystem.IsWindows();
            var psi = new ProcessStartInfo
            {
                FileName = isWindows ? "cmd.exe" : "/bin/sh",
                Arguments = isWindows ? $"/c {launchCommand}" : $"-c \"{launchCommand}\"",
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            var managed = new ManagedProcess(process);

            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                lock (managed.OutputLock)
                {
                    if (managed.Output.Length > 50_000)
                        managed.Output.Remove(0, managed.Output.Length - 40_000);
                    managed.Output.AppendLine(e.Data);
                }
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                lock (managed.OutputLock)
                {
                    if (managed.Output.Length > 50_000)
                        managed.Output.Remove(0, managed.Output.Length - 40_000);
                    managed.Output.AppendLine($"[ERR] {e.Data}");
                }
            };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            _processes[key] = managed;
            _logger.LogInformation("Launched {Name} (key={Key}, PID={Pid})", name, key, process.Id);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to launch {Name} (key={Key})", name, key);
            return false;
        }
    }

    private void StopByKey(string key)
    {
        if (!_processes.TryRemove(key, out var mp)) return;
        try
        {
            if (!mp.Process.HasExited)
            {
                mp.Process.Kill(entireProcessTree: true);
                mp.Process.WaitForExit(5000);
            }
            _logger.LogInformation("Stopped process key={Key}", key);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error stopping process key={Key}", key);
        }
        finally
        {
            mp.Process.Dispose();
        }
    }

    private void StopByPrefix(string prefix)
    {
        foreach (var key in _processes.Keys.ToList())
        {
            if (key == prefix || key.StartsWith($"{prefix}:"))
                StopByKey(key);
        }
    }

    private sealed class ManagedProcess(Process process)
    {
        public Process Process { get; } = process;
        public System.Text.StringBuilder Output { get; } = new();
        public object OutputLock { get; } = new();
    }
}
