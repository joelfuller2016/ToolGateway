using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace ToolGateway.Host.Services;

public sealed class ProxyApiRegistry
{
    private readonly ConcurrentDictionary<string, ProxyApiConfig> _apis = new(StringComparer.OrdinalIgnoreCase);
    private readonly IConfiguration _configuration;
    private readonly ILogger<ProxyApiRegistry> _logger;
    private readonly string _settingsPath;
    private readonly object _saveLock = new();

    public event Action? OnConfigChanged;

    public ProxyApiRegistry(IConfiguration configuration, ILogger<ProxyApiRegistry> logger, IWebHostEnvironment env)
    {
        _configuration = configuration;
        _logger = logger;
        _settingsPath = Path.Combine(env.ContentRootPath, "appsettings.json");
    }

    public void LoadFromConfiguration()
    {
        var settings = new ProxySettings();
        _configuration.GetSection("Proxy").Bind(settings);

        _apis.Clear();

        foreach (var api in settings.Apis)
        {
            if (!string.IsNullOrWhiteSpace(api.Name) && !string.IsNullOrWhiteSpace(api.BaseUrl))
            {
                _apis[api.Name] = api;
            }
        }

        _logger.LogInformation("Loaded {Count} proxy API configurations", _apis.Count);
    }

    public ProxyApiConfig? GetApi(string name) =>
        _apis.TryGetValue(name, out var config) ? config : null;

    public IReadOnlyList<ProxyApiConfig> GetAll() =>
        _apis.Values.OrderBy(a => a.Name).ToList();

    public void AddOrUpdate(ProxyApiConfig config)
    {
        // Store a defensive copy so callers can't mutate the stored config
        _apis[config.Name] = new ProxyApiConfig
        {
            Name = config.Name,
            BaseUrl = config.BaseUrl,
            Description = config.Description,
            Enabled = config.Enabled,
            TimeoutSeconds = Math.Clamp(config.TimeoutSeconds, 1, 300),
            DefaultHeaders = new Dictionary<string, string>(config.DefaultHeaders)
        };
        SaveToSettings();
        var handler = OnConfigChanged;
        handler?.Invoke();
    }

    public bool Remove(string name)
    {
        var removed = _apis.TryRemove(name, out _);
        if (removed)
        {
            SaveToSettings();
            var handler = OnConfigChanged;
            handler?.Invoke();
        }
        return removed;
    }

    private void SaveToSettings()
    {
        lock (_saveLock)
        {
            try
            {
                var json = File.ReadAllText(_settingsPath);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                using var ms = new MemoryStream();
                using var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true });

                writer.WriteStartObject();

                foreach (var prop in root.EnumerateObject())
                {
                    if (prop.Name == "Proxy")
                        continue; // We'll rewrite this section
                    prop.WriteTo(writer);
                }

                // Write updated Proxy section
                writer.WritePropertyName("Proxy");
                writer.WriteStartObject();
                writer.WritePropertyName("Apis");
                writer.WriteStartArray();

                foreach (var api in _apis.Values.OrderBy(a => a.Name))
                {
                    writer.WriteStartObject();
                    writer.WriteString("Name", api.Name);
                    writer.WriteString("BaseUrl", api.BaseUrl);
                    if (api.Description is not null)
                        writer.WriteString("Description", api.Description);
                    writer.WriteBoolean("Enabled", api.Enabled);
                    writer.WriteNumber("TimeoutSeconds", api.TimeoutSeconds);

                    if (api.DefaultHeaders.Count > 0)
                    {
                        writer.WritePropertyName("DefaultHeaders");
                        writer.WriteStartObject();
                        foreach (var (key, value) in api.DefaultHeaders)
                            writer.WriteString(key, value);
                        writer.WriteEndObject();
                    }

                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();

                writer.WriteEndObject();
                writer.Flush();

                // Atomic write: write to temp file then rename to avoid corruption on crash
                var tempPath = _settingsPath + ".tmp";
                File.WriteAllBytes(tempPath, ms.ToArray());
                File.Move(tempPath, _settingsPath, overwrite: true);
                _logger.LogInformation("Saved {Count} proxy API configurations to appsettings.json", _apis.Count);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to save proxy settings");
            }
        }
    }
}
