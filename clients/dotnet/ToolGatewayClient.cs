// ToolGateway Service Discovery Client for .NET apps.
// Drop this file into any .NET project. On startup, it discovers services
// from ToolGateway and provides both proxy URLs and direct URLs.
//
// Usage:
//   var gateway = new ToolGatewayClient();
//   var flaresolverr = await gateway.LookupAsync("flaresolverr");
//   Console.WriteLine(flaresolverr.ProxyUrl);  // http://localhost:5234/proxy/flaresolverr
//   Console.WriteLine(flaresolverr.DirectUrl); // http://localhost:8191
//
//   // With fallback
//   var url = await gateway.GetUrlAsync("ai-router", fallback: "http://localhost:5256");
//
//   // A gateway that requires credentials: pass a gateway API key (tgk_...) with the gateway.admin
//   // scope, which discovery needs, or set TOOLGATEWAY_API_KEY. It is sent as X-API-Key; without
//   // one, requests are sent as before.
//   var keyed = new ToolGatewayClient(apiKey: "tgk_...");

using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace ToolGateway.Client;

public sealed class ToolGatewayClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _gatewayUrl;
    private readonly bool _useProxy;
    private readonly Dictionary<string, ServiceInfo> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Creates a client for the gateway at <paramref name="gatewayUrl"/>.</summary>
    /// <param name="gatewayUrl">Gateway address; defaults to TOOLGATEWAY_URL, then http://localhost:5234.</param>
    /// <param name="useProxy">Prefer proxy URLs; defaults to TOOLGATEWAY_USE_PROXY, then true.</param>
    /// <param name="timeoutSeconds">Request timeout.</param>
    /// <param name="apiKey">
    /// Optional gateway API key (tgk_...) with the gateway.admin scope, which discovery needs; sent as X-API-Key and
    /// defaults to TOOLGATEWAY_API_KEY. Needed when the gateway does not trust local callers or the client runs on
    /// another machine.
    /// </param>
    public ToolGatewayClient(
        string? gatewayUrl = null,
        bool? useProxy = null,
        int timeoutSeconds = 3,
        string? apiKey = null)
    {
        _gatewayUrl = (gatewayUrl
            ?? Environment.GetEnvironmentVariable("TOOLGATEWAY_URL")
            ?? "http://localhost:5234").TrimEnd('/');

        _useProxy = useProxy
            ?? Environment.GetEnvironmentVariable("TOOLGATEWAY_USE_PROXY")?.Equals("true", StringComparison.OrdinalIgnoreCase)
            ?? true;

        _http = new HttpClient
        {
            BaseAddress = new Uri(_gatewayUrl),
            Timeout = TimeSpan.FromSeconds(timeoutSeconds)
        };

        var key = (apiKey ?? Environment.GetEnvironmentVariable("TOOLGATEWAY_API_KEY"))?.Trim();
        if (!string.IsNullOrEmpty(key))
            _http.DefaultRequestHeaders.TryAddWithoutValidation("X-API-Key", key);
    }

    /// <summary>Discover all services, optionally filtered by tag or type.</summary>
    public async Task<List<ServiceInfo>> DiscoverAsync(string? tag = null, string? type = null, CancellationToken ct = default)
    {
        try
        {
            var query = new List<string>();
            if (tag is not null) query.Add($"tag={Uri.EscapeDataString(tag)}");
            if (type is not null) query.Add($"type={Uri.EscapeDataString(type)}");
            var qs = query.Count > 0 ? "?" + string.Join("&", query) : "";

            var resp = await _http.GetFromJsonAsync<DiscoveryResponse>($"/api/discovery{qs}", ct);
            var services = new List<ServiceInfo>();

            foreach (var api in resp?.Apis ?? [])
            {
                var svc = new ServiceInfo(api.Name, api.ProxyUrl, api.DirectUrl,
                    api.Healthy, api.Description, api.Tags, api.ServiceType);
                _cache[svc.Name] = svc;
                if (!string.IsNullOrEmpty(svc.ServiceType))
                    _cache[$"type:{svc.ServiceType}"] = svc;
                services.Add(svc);
            }
            return services;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ToolGateway] Discovery failed: {ex.Message}");
            return [];
        }
    }

    /// <summary>Lookup a single service by type (e.g., "flaresolverr", "ai-router").</summary>
    public async Task<ServiceInfo?> LookupAsync(string serviceType, CancellationToken ct = default)
    {
        if (_cache.TryGetValue($"type:{serviceType}", out var cached))
            return cached;

        try
        {
            var resp = await _http.GetAsync($"/api/discovery/lookup/{Uri.EscapeDataString(serviceType)}", ct);
            if (!resp.IsSuccessStatusCode) return null;

            var api = await resp.Content.ReadFromJsonAsync<ApiEntry>(ct);
            if (api is null) return null;

            var svc = new ServiceInfo(api.Name, api.ProxyUrl, api.DirectUrl,
                true, api.Description, api.Tags, api.ServiceType);
            _cache[svc.Name] = svc;
            _cache[$"type:{serviceType}"] = svc;
            return svc;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ToolGateway] Lookup failed for '{serviceType}': {ex.Message}");
            return null;
        }
    }

    /// <summary>Get a service URL with fallback. Best for configuration.</summary>
    public async Task<string> GetUrlAsync(string serviceType, string? fallback = null, bool? useProxy = null, CancellationToken ct = default)
    {
        var svc = await LookupAsync(serviceType, ct);
        if (svc is not null)
            return (useProxy ?? _useProxy) ? svc.ProxyUrl : svc.DirectUrl;

        if (fallback is not null)
            return fallback;

        throw new InvalidOperationException(
            $"Service '{serviceType}' not found and no fallback provided. Is ToolGateway running at {_gatewayUrl}?");
    }

    public void Dispose() => _http.Dispose();

    private sealed record DiscoveryResponse(
        [property: JsonPropertyName("gateway")] string Gateway,
        [property: JsonPropertyName("apis")] List<ApiEntry> Apis);

    private sealed record ApiEntry(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("proxyUrl")] string ProxyUrl,
        [property: JsonPropertyName("directUrl")] string DirectUrl,
        [property: JsonPropertyName("healthy")] bool Healthy,
        [property: JsonPropertyName("description")] string Description,
        [property: JsonPropertyName("tags")] List<string> Tags,
        [property: JsonPropertyName("serviceType")] string ServiceType);
}

/// <summary>Represents a discovered service with both proxy and direct URLs.</summary>
public sealed record ServiceInfo(
    string Name,
    string ProxyUrl,
    string DirectUrl,
    bool Healthy,
    string Description,
    List<string> Tags,
    string ServiceType)
{
    /// <summary>Returns the preferred URL based on TOOLGATEWAY_USE_PROXY setting.</summary>
    public string Url => (Environment.GetEnvironmentVariable("TOOLGATEWAY_USE_PROXY") ?? "true")
        .Equals("true", StringComparison.OrdinalIgnoreCase) ? ProxyUrl : DirectUrl;
}
