using System.Collections.Concurrent;

namespace ToolGateway.Host.Services;

public sealed class ProxyLogService
{
    private readonly ConcurrentQueue<ProxyLogEntry> _entries = new();
    private volatile int _maxEntries = 1000;

    public event Action? OnLogAdded;

    public void Configure(int maxEntries) => _maxEntries = maxEntries;

    public void Add(ProxyLogEntry entry)
    {
        _entries.Enqueue(entry);

        // Trim to max
        while (_entries.Count > _maxEntries && _entries.TryDequeue(out _)) { }

        try { OnLogAdded?.Invoke(); } catch { /* Don't let subscriber errors crash the logger */ }
    }

    public IReadOnlyList<ProxyLogEntry> GetAll() => _entries.Reverse().ToList();

    public IReadOnlyList<ProxyLogEntry> GetByApi(string apiName) =>
        _entries.Where(e => e.ApiName.Equals(apiName, StringComparison.OrdinalIgnoreCase))
                .Reverse()
                .ToList();

    public void Clear() => _entries.Clear();

    public int Count => _entries.Count;
}
