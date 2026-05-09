using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ToolGateway.Host.Data;

namespace ToolGateway.Host.Services;

/// <summary>
/// Registry for proxy API configurations, backed by SQLite via EF Core.
/// Maintains an in-memory <see cref="ConcurrentDictionary{TKey,TValue}"/> cache for fast reads.
/// </summary>
public sealed class ProxyApiRegistry
{
    private readonly ConcurrentDictionary<string, ProxyApiConfig> _apis = new(StringComparer.OrdinalIgnoreCase);
    private readonly IDbContextFactory<ToolGatewayDbContext> _dbFactory;
    private readonly ILogger<ProxyApiRegistry> _logger;

    public event Action? OnConfigChanged;

    public ProxyApiRegistry(IDbContextFactory<ToolGatewayDbContext> dbFactory, ILogger<ProxyApiRegistry> logger)
    {
        _dbFactory = dbFactory;
        _logger = logger;
    }

    /// <summary>
    /// Loads proxy API configurations from the SQLite database into the in-memory cache.
    /// </summary>
    public async Task LoadFromDatabaseAsync()
    {
        await using var db = _dbFactory.CreateDbContext();
        var entities = await db.ProxyApiSettings.ToListAsync();

        _apis.Clear();

        foreach (var entity in entities)
        {
            var config = MapToConfig(entity);
            if (!string.IsNullOrWhiteSpace(config.Name) && !string.IsNullOrWhiteSpace(config.BaseUrl))
            {
                _apis[config.Name] = config;
            }
        }

        _logger.LogInformation("Loaded {Count} proxy API configurations from database", _apis.Count);
    }

    public ProxyApiConfig? GetApi(string name) =>
        _apis.TryGetValue(name, out var config) ? config : null;

    public IReadOnlyList<ProxyApiConfig> GetAll() =>
        _apis.Values.OrderBy(a => a.Name).ToList();

    public async Task AddOrUpdateAsync(ProxyApiConfig config)
    {
        // Store a defensive copy in cache
        var cached = new ProxyApiConfig
        {
            Name = config.Name,
            BaseUrl = config.BaseUrl,
            Description = config.Description,
            Enabled = config.Enabled,
            TimeoutSeconds = Math.Clamp(config.TimeoutSeconds, 1, 300),
            DefaultHeaders = new Dictionary<string, string>(config.DefaultHeaders),
            Tags = new List<string>(config.Tags ?? []),
            ServiceType = config.ServiceType
        };

        // Persist to SQLite
        await using var db = _dbFactory.CreateDbContext();
        var existing = await db.ProxyApiSettings.FirstOrDefaultAsync(x => x.Name == config.Name);
        if (existing is not null)
        {
            existing.BaseUrl = cached.BaseUrl;
            existing.Description = cached.Description;
            existing.Enabled = cached.Enabled;
            existing.TimeoutSeconds = cached.TimeoutSeconds;
            existing.DefaultHeadersJson = JsonSerializer.Serialize(cached.DefaultHeaders);
            existing.TagsJson = JsonSerializer.Serialize(cached.Tags);
            existing.ServiceType = cached.ServiceType;
        }
        else
        {
            db.ProxyApiSettings.Add(MapToEntity(cached));
        }
        await db.SaveChangesAsync();

        // Update cache
        _apis[cached.Name] = cached;

        _logger.LogInformation("Saved proxy API configuration '{Name}' to database", cached.Name);
        OnConfigChanged?.Invoke();
    }

    public async Task<bool> RemoveAsync(string name)
    {
        await using var db = _dbFactory.CreateDbContext();
        var entity = await db.ProxyApiSettings.FirstOrDefaultAsync(x => x.Name == name);
        if (entity is null)
        {
            _apis.TryRemove(name, out _);
            return false;
        }

        db.ProxyApiSettings.Remove(entity);
        await db.SaveChangesAsync();

        var removed = _apis.TryRemove(name, out _);
        _logger.LogInformation("Removed proxy API configuration '{Name}' from database", name);
        OnConfigChanged?.Invoke();
        return true;
    }

    private ProxyApiConfig MapToConfig(ProxyApiSettingEntity entity)
    {
        Dictionary<string, string> headers;
        try
        {
            headers = JsonSerializer.Deserialize<Dictionary<string, string>>(entity.DefaultHeadersJson) ?? new();
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Failed to deserialize DefaultHeaders for proxy API '{Name}', using empty headers", entity.Name);
            headers = new();
        }

        List<string> tags;
        try
        {
            tags = JsonSerializer.Deserialize<List<string>>(entity.TagsJson ?? "[]") ?? [];
        }
        catch
        {
            tags = [];
        }

        return new ProxyApiConfig
        {
            Name = entity.Name,
            BaseUrl = entity.BaseUrl,
            Description = entity.Description,
            Enabled = entity.Enabled,
            TimeoutSeconds = entity.TimeoutSeconds,
            DefaultHeaders = headers,
            Tags = tags,
            ServiceType = entity.ServiceType
        };
    }

    private static ProxyApiSettingEntity MapToEntity(ProxyApiConfig config) => new()
    {
        Name = config.Name,
        BaseUrl = config.BaseUrl,
        Description = config.Description,
        Enabled = config.Enabled,
        TimeoutSeconds = config.TimeoutSeconds,
        DefaultHeadersJson = JsonSerializer.Serialize(config.DefaultHeaders),
        TagsJson = JsonSerializer.Serialize(config.Tags ?? []),
        ServiceType = config.ServiceType
    };
}
