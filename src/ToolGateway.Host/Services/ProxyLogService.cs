namespace ToolGateway.Host.Services;

public sealed class ProxyLogService
{
    private readonly LinkedList<ProxyLogEntry> _entries = new();
    private readonly object _lock = new();
    private volatile int _maxEntries = 1000;

    public event Action? OnLogAdded;

    public void Configure(int maxEntries) => _maxEntries = maxEntries;

    public void Add(ProxyLogEntry entry)
    {
        lock (_lock)
        {
            _entries.AddFirst(entry);

            // Trim oldest entries from the tail
            while (_entries.Count > _maxEntries)
                _entries.RemoveLast();
        }

        try { OnLogAdded?.Invoke(); } catch { /* Don't let subscriber errors crash the logger */ }
    }

    /// <summary>Returns entries newest-first (natural insertion order — no reversal needed).</summary>
    public IReadOnlyList<ProxyLogEntry> GetAll()
    {
        lock (_lock)
        {
            return _entries.ToList();
        }
    }

    public IReadOnlyList<ProxyLogEntry> GetByApi(string apiName)
    {
        lock (_lock)
        {
            return _entries
                .Where(e => e.ApiName.Equals(apiName, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
        }
    }

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _entries.Count;
            }
        }
    }
}
